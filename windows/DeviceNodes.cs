using System.Runtime.InteropServices;

namespace P4Display;

internal static class DeviceNodes
{
    [DllImport("cfgmgr32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    internal static extern uint CM_Locate_DevNodeW(out uint node, string id, uint flags);
    [DllImport("cfgmgr32.dll")]
    static extern uint CM_Get_DevNode_Status(out uint status, out uint problem, uint node, uint flags);
    [DllImport("cfgmgr32.dll")]
    static extern uint CM_Disable_DevNode(uint node, uint flags);
    [DllImport("cfgmgr32.dll")]
    static extern uint CM_Enable_DevNode(uint node, uint flags);

    const uint Started = 8, Disabled = 22;
    internal enum Action { None, Enable, Disable }

    internal static Action Decide(bool requested, uint status, uint problem)
    {
        if (requested && problem == Disabled) return Action.Enable;
        if (!requested && problem == 0 && (status & Started) != 0) return Action.Disable;
        return Action.None;
    }

    internal static bool IsStarted(string instance) =>
        CM_Locate_DevNodeW(out var node, instance, 0) == 0 &&
        CM_Get_DevNode_Status(out var status, out var problem, node, 0) == 0 &&
        (status & Started) != 0 && problem == 0;

    internal static void SetAdapter(bool requested)
    {
        const uint noUi = 4, persist = 8;
        var id = Driver.OwnedInstance();
        if (id == null || CM_Locate_DevNodeW(out var node, id, 0) != 0 ||
            CM_Get_DevNode_Status(out var status, out var problem, node, 0) != 0) return;
        // A PnP transition can take more than one poll. Always read the actual
        // state again on the next pass, including after a veto or a reset.
        var rc = Decide(requested, status, problem) switch
        {
            Action.Enable => CM_Enable_DevNode(node, 0),
            Action.Disable => CM_Disable_DevNode(node, noUi | persist),
            _ => 0u
        };
        if (rc != 0) throw new IOException($"P4 adapter state change failed (CONFIGRET {rc}).");
    }
}
