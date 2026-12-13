"""Offline checks for the public flash installer. No serial port or board needed."""

import struct
import tempfile
import unittest
from pathlib import Path
from unittest.mock import patch

from firmware import flash

INFO = """Chip type:          ESP32-P4 (revision v1.3)
MAC:                02:00:00:00:00:01
Detected flash size: 32MB"""
SECURITY = "Secure Boot: Disabled\nFlash Encryption: Disabled"


def image(size: int, name: bytes = b"") -> bytes:
    data = bytearray(size)
    data[0] = 0xE9
    data[12] = 18
    struct.pack_into("<HH", data, 15, 100, 199)
    data[80 : 80 + len(name)] = name
    return bytes(data)


def apply(source: bytes, writes: list[tuple[int, bytes]]) -> bytes:
    result = bytearray(source)
    for offset, segment in writes:
        result[offset : offset + len(segment)] = segment
    return bytes(result)


def firmware() -> flash.Firmware:
    return flash.Firmware(
        image(flash.TABLE - flash.BOOT),
        b"T" * flash.SECTOR,
        image(flash.CAPACITY, b"p4screen"),
    )


class DeviceTests(unittest.TestCase):
    def test_supported_board(self) -> None:
        self.assertEqual(flash.validate_board(INFO, SECURITY), "020000000001")

    def test_unknown_boards_and_security_fail_closed(self) -> None:
        for info in (
            INFO.replace("1.3", "3.1"),
            INFO.replace("32MB", "16MB"),
            INFO.replace("ESP32-P4", "ESP32-S3"),
            INFO.replace("MAC:", ""),
        ):
            with self.subTest(info=info), self.assertRaises(flash.FlashError):
                flash.validate_board(info, SECURITY)
        for state in (
            "",
            "Secure Boot: Disabled",
            SECURITY.replace("Disabled", "Enabled", 1),
            SECURITY.replace("Encryption: Disabled", "Encryption: Enabled"),
        ):
            with self.subTest(state=state), self.assertRaises(flash.FlashError):
                flash.validate_board(INFO, state)

    def test_bridge_changed_before_command(self) -> None:
        board = flash.Device("COM9", "first")
        with (
            patch.object(flash, "checked_port", return_value="second"),
            patch("subprocess.run") as run,
        ):
            with self.assertRaises(flash.FlashError):
                board.run("read-mac")
            run.assert_not_called()

    def test_wrong_chip_or_name(self) -> None:
        self.assertFalse(flash.is_screen(image(512, b"unrelated")))
        self.assertFalse(flash.is_screen(b""))
        app = bytearray(image(512, b"p4screen"))
        struct.pack_into("<H", app, 15, 300)
        self.assertFalse(flash.is_screen(bytes(app)))


class LayoutTests(unittest.TestCase):
    blank = b"\xff" * flash.FLASH_SIZE
    fw = firmware()
    table = b"F" * flash.SECTOR
    factory = apply(
        blank,
        [
            (flash.BOOT, fw.boot),
            (flash.TABLE, table),
            (0x9000, b"NVS"),
            (0x10000, b"factory app"),
            (0x810000, b"storage"),
        ],
    )

    def setUp(self) -> None:
        layout = patch.object(flash, "FACTORY_LAYOUT", flash.digest(self.table))
        layout.start()
        self.addCleanup(layout.stop)

    def round_trip(self, source: bytes, addresses: list[int]) -> None:
        writes = flash.plan_writes(source, self.fw, None)
        self.assertEqual([offset for offset, _ in writes], addresses)
        installed = apply(source, writes)
        self.assertEqual(flash.plan_writes(installed, self.fw, None), [])
        restored = apply(installed, flash.plan_writes(installed, self.fw, source))
        self.assertEqual(restored, source)

    def test_factory_round_trip(self) -> None:
        self.round_trip(self.factory, [flash.SLOT, flash.TABLE])

    def test_blank_round_trip(self) -> None:
        self.round_trip(self.blank, [flash.SLOT, flash.BOOT, flash.TABLE])

    def test_update_changes_only_app(self) -> None:
        installed = apply(self.factory, flash.plan_writes(self.factory, self.fw, None))
        modified = apply(installed, [(flash.SLOT + 512, b"old version")])
        self.assertEqual(
            flash.plan_writes(modified, self.fw, None), [(flash.SLOT, self.fw.app)]
        )

    def test_reject_unknown_layout_and_occupied_slot(self) -> None:
        for offset in (flash.TABLE, flash.SLOT, flash.BOOT):
            with self.subTest(offset=offset), self.assertRaises(flash.FlashError):
                flash.plan_writes(apply(self.factory, [(offset, b"!")]), self.fw, None)
        with self.assertRaises(flash.FlashError):
            flash.plan_writes(self.factory[:-1], self.fw, None)

    def test_restore_never_overwrites_unrelated_changes(self) -> None:
        installed = apply(self.factory, flash.plan_writes(self.factory, self.fw, None))
        for offset in (0, flash.BOOT + 512, 0x9000, 0x10000, flash.FLASH_SIZE - 1):
            with self.subTest(offset=offset), self.assertRaises(flash.FlashError):
                flash.plan_writes(
                    apply(installed, [(offset, b"!")]), self.fw, self.factory
                )

    def test_backup_cannot_be_replaced_or_silently_corrupted(self) -> None:
        with tempfile.TemporaryDirectory() as name:
            folder = Path(name)
            flash.save_original(folder, self.factory)
            flash.save_original(folder, self.blank)
            self.assertEqual(flash.load_original(folder), self.factory)
            (folder / "original.sha256").write_text("invalid")
            with self.assertRaises(flash.FlashError):
                flash.load_original(folder)


if __name__ == "__main__":
    unittest.main()
