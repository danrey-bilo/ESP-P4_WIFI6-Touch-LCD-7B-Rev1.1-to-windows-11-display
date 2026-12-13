"""Backup-first installer for Waveshare 7B Rev1.1. Runs esptool as a separate CLI."""

import argparse
import hashlib
import os
import re
import struct
import subprocess
import sys
import tempfile
from dataclasses import dataclass
from pathlib import Path

ROOT = Path(__file__).resolve().parent
FLASH_SIZE = 32 * 1024 * 1024
BOOT = 0x2000
TABLE = 0x8000
SECTOR = 0x1000
SLOT = 0xF10000
CAPACITY = 0x100000
FACTORY_LAYOUT = "3fa95b7376a180f71d024e8ef099c1496561ba855b55199458d642e46cbb92fd"
SCREEN_LAYOUT = "528f84e5b35fff3dd06025990d754e574ccbd448d1058e535dddaf0659c56744"


class FlashError(Exception):
    """Stop before proceeding when a device, file or command is unexpected."""


def require(condition: bool, message: str) -> None:
    if not condition:
        raise FlashError(message)


def digest(data: bytes) -> str:
    return hashlib.sha256(data).hexdigest()


def is_p4(image: bytes) -> bool:
    return len(image) >= 24 and image[0] == 0xE9 and image[12:14] == b"\x12\0"


def is_screen(image: bytes) -> bool:
    return (
        is_p4(image)
        and len(image) > 112
        and image[80:112].split(b"\0", 1)[0] == b"p4screen"
        and struct.unpack_from("<HH", image, 15) == (100, 199)
    )


@dataclass(frozen=True)
class Firmware:
    boot: bytes
    table: bytes
    app: bytes

    @classmethod
    def load(cls, folder: Path) -> "Firmware":
        checksums = {}
        for line in (
            (folder / "SHA256SUMS.txt").read_text(encoding="ascii").splitlines()
        ):
            checksum, name = line.split(maxsplit=1)
            checksums[name] = checksum

        def read(name: str) -> bytes:
            data = (folder / name).read_bytes()
            require(digest(data) == checksums.get(name), f"Invalid checksum for {name}")
            return data

        boot = read("bootloader.bin")
        table = read("partition-table.bin")
        app = read("p4screen.bin")
        require(is_p4(boot) and len(boot) <= TABLE - BOOT, "Invalid bootloader")
        require(digest(table) == SCREEN_LAYOUT, "Invalid partition table")
        require(
            is_screen(app) and len(app) <= CAPACITY, "Expected P4 Display for rev 1.x"
        )
        return cls(
            boot.ljust(TABLE - BOOT, b"\xff"),
            table.ljust(SECTOR, b"\xff"),
            app.ljust(CAPACITY, b"\xff"),
        )


def validate_board(info: str, security: str) -> str:
    require(
        bool(re.search(r"Chip type:\s+ESP32-P4 \(revision v1\.\d{1,2}\)", info)),
        "Expected ESP32-P4 rev 1.x",
    )
    require("Detected flash size: 32MB" in info, "Expected 32 MB flash")
    require(
        "Secure Boot: Disabled" in security
        and "Flash Encryption: Disabled" in security,
        "Secure Boot or flash encryption enabled, or unrecognized security state",
    )
    match = re.search(
        r"(?m)^\s*MAC:\s*((?:[0-9a-f]{2}:){5}[0-9a-f]{2})\s*$", info, re.IGNORECASE
    )
    if not match:
        raise FlashError("Board identity not found")
    return match[1].replace(":", "").lower()


def check_layout(image: bytes, fw: Firmware) -> str:
    require(len(image) == FLASH_SIZE, "Incomplete flash backup")
    if image.count(0xFF) == FLASH_SIZE:
        return "blank"
    table = image[TABLE : TABLE + SECTOR]
    slot = image[SLOT : SLOT + CAPACITY]
    require(is_p4(image[BOOT:TABLE]), "No compatible bootloader")
    if table == fw.table:
        require(is_screen(slot), "Unexpected application in display slot")
        return "screen"
    require(
        digest(table) == FACTORY_LAYOUT, "Unknown partition layout. No write permitted."
    )
    require(slot == b"\xff" * CAPACITY, "The display slot is occupied")
    return "factory"


def plan_writes(
    current: bytes, fw: Firmware, restore: bytes | None
) -> list[tuple[int, bytes]]:
    layout = check_layout(current, fw)
    original = None
    if restore is not None:
        require(layout == "screen", "Only an installed display can be restored")
        original = check_layout(restore, fw)
        # Preserve every byte outside the three regions this installer owns.
        require(
            current[:BOOT] == restore[:BOOT]
            and current[TABLE + SECTOR : SLOT] == restore[TABLE + SECTOR : SLOT]
            and current[SLOT + CAPACITY :] == restore[SLOT + CAPACITY :],
            "Other flash contents changed. Automatic restore refused.",
        )
        if original != "blank":
            require(current[BOOT:TABLE] == restore[BOOT:TABLE], "Bootloader changed")
        target = Firmware(
            restore[BOOT:TABLE],
            restore[TABLE : TABLE + SECTOR],
            restore[SLOT : SLOT + CAPACITY],
        )
    else:
        target = fw

    # On a factory board the bootloader, application, NVS and storage are kept.
    # Select the new partition only after the display slot is verified.
    writes = [(SLOT, target.app)]
    if layout == "blank" or original == "blank":
        writes.append((BOOT, target.boot))
    writes.append((TABLE, target.table))
    return [
        (addr, data)
        for addr, data in writes
        if current[addr : addr + len(data)] != data
    ]


def checked_port(port: str) -> str:
    from serial.tools.list_ports import comports

    bridges = [
        item
        for item in comports()
        if (item.vid, item.pid) == (0x1A86, 0x55D3)
        and item.device.upper() == port.upper()
    ]
    require(
        len(bridges) == 1 and bool(bridges[0].serial_number),
        "Use the USB TO UART port of the 7B (CH343). Check the COM number.",
    )
    return str(bridges[0].serial_number)


@dataclass(frozen=True)
class Device:
    port: str
    bridge: str

    def run(self, *args: str, reset: bool = False) -> str:
        require(checked_port(self.port) == self.bridge, "USB device changed")
        command = [
            sys.executable,
            "-m",
            "esptool",
            "--chip",
            "esp32p4",
            "--port",
            self.port,
            "--baud",
            "1500000",
            "--after",
            "hard-reset" if reset else "no-reset",
            *args,
        ]
        result = subprocess.run(
            command,
            env={**os.environ, "NO_COLOR": "1", "PYTHONUTF8": "1"},
            stdout=subprocess.PIPE,
            stderr=subprocess.STDOUT,
            encoding="utf-8",
            errors="replace",
            check=False,
        )
        if result.returncode:
            raise FlashError(result.stdout[-1600:])
        return result.stdout

    def identify(self) -> str:
        return validate_board(self.run("flash-id"), self.run("get-security-info"))

    def snapshot(self, folder: Path) -> bytes:
        print(
            "Reading 32 MiB. Keep USB connected. This can take several minutes.",
            flush=True,
        )
        with tempfile.TemporaryDirectory(dir=folder) as temp:
            path = Path(temp) / "flash.bin"
            self.run("read-flash", "0", hex(FLASH_SIZE), str(path))
            image = path.read_bytes()
            require(len(image) == FLASH_SIZE, "Incomplete flash read")
            print("Verifying backup against the board...", flush=True)
            self.run("verify-flash", "0", str(path))
        return image

    def write(self, address: int, data: bytes) -> None:
        print(f"Writing and verifying {len(data)} bytes at {address:#x}...", flush=True)
        with tempfile.TemporaryDirectory() as temp:
            path = Path(temp) / "segment.bin"
            path.write_bytes(data)
            self.run("write-flash", "--flash-size", "keep", hex(address), str(path))
            self.run("verify-flash", hex(address), str(path))


def save_original(folder: Path, image: bytes) -> None:
    path = folder / "original.bin"
    checksum = folder / "original.sha256"
    if path.exists() or checksum.exists():
        load_original(folder)
        return
    with path.open("xb") as stream:
        stream.write(image)
    require(path.read_bytes() == image, "Backup disk verification failed")
    with checksum.open("x", encoding="ascii") as stream:
        stream.write(digest(image) + "\n")
    print("Keep this folder private and copy it to a safe location:", folder)


def load_original(folder: Path) -> bytes:
    data = (folder / "original.bin").read_bytes()
    require(
        len(data) == FLASH_SIZE
        and digest(data) == (folder / "original.sha256").read_text().strip(),
        "Backup checksum mismatch",
    )
    return data


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("action", choices=["check", "install", "restore"])
    parser.add_argument("--port", help="USB TO UART, e.g. COM4")
    args = parser.parse_args()
    fw = Firmware.load(ROOT)
    if args.action == "check":
        print("OK: 7B firmware package, SHA-256, layout and P4 v1.x image headers")
        return
    require(bool(args.port), "Specify --port COM<number>")
    from importlib.metadata import version

    require(
        version("esptool") == "5.7.0",
        "Install esptool==5.7.0 in this Python environment",
    )
    board = Device(args.port, checked_port(args.port))
    identity = board.identify()
    folder = ROOT / "backups" / identity
    folder.mkdir(parents=True, exist_ok=True)
    restore = load_original(folder) if args.action == "restore" else None
    image = board.snapshot(folder)
    writes = plan_writes(image, fw, restore)
    if restore is None:
        save_original(folder, image)
    if not writes:
        board.run("read-mac", reset=True)
        print("Already up to date.")
        return
    print(
        f"ESP32-P4 v1.x on {board.port}. Only proceed with the 1024x600 Waveshare 7B Rev1.1."
    )
    print(
        "Regions:",
        ", ".join(f"{address:#x} ({len(data)} bytes)" for address, data in writes),
    )
    answer = input(f"Type {args.action.upper()} to confirm: ")
    require(answer.strip() == args.action.upper(), "Cancelled before writing.")
    require(board.identify() == identity, "Board identity changed")
    for address, data in writes:
        board.write(address, data)
    board.run("read-mac", reset=True)
    print("Verified. Board restarted.")


if __name__ == "__main__":
    try:
        main()
    except (FlashError, OSError, ValueError, ImportError, EOFError) as exc:
        raise SystemExit(
            f"Stopped: {exc}\nKeep the backup. If needed, reset the board."
        ) from exc
