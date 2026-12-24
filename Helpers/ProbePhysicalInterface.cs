using System;
using System.Runtime.InteropServices;

namespace XrayUI.Helpers;

// Read-only Windows IP Helper query. A tunnel can present as Ethernet; its name/type
// and even a gateway are not sufficient evidence that a probe will leave the active VPN.
internal static unsafe partial class ProbePhysicalInterface
{
    // MIB_IF_ROW2 (netioapi.h). Keep the full native structure, including the trailing
    // counters that GetIfEntry2 fills even though the probe only reads flags/status.
    [StructLayout(LayoutKind.Sequential)]
    private struct IfRow
    {
        internal ulong Luid;
        internal uint Index;
        internal Guid InterfaceGuid;
        internal fixed ushort Alias[257];
        internal fixed ushort Description[257];
        internal uint AddressLength;
        internal fixed byte Address[32];
        internal fixed byte PermanentAddress[32];
        internal uint Mtu, Type, TunnelType, MediaType, PhysicalMediumType, AccessType, DirectionType;
        internal byte Flags;
        internal uint OperStatus, AdminStatus, MediaConnectState;
        internal Guid NetworkGuid;
        internal uint ConnectionType;
        internal fixed ulong SpeedsAndCounters[20];
    }

    internal static int NativeRowSize => sizeof(IfRow);
    internal static bool IsVerified(string id)
    {
        if (!Guid.TryParse(id, out var guid) || NativeRowSize != 1352) return false;
        IfRow row = default;
        if (ConvertInterfaceGuidToLuid(&guid, &row.Luid) != 0 || GetIfEntry2(&row) != 0) return false;
        // Bit 0: hardware interface; bit 1: filter; bit 7: endpoint interface.
        return (row.Flags & 0x83) == 1 && row.TunnelType == 0 && row.OperStatus == 1;
    }

    [LibraryImport("iphlpapi.dll")]
    private static partial uint ConvertInterfaceGuidToLuid(Guid* guid, ulong* luid);
    [LibraryImport("iphlpapi.dll")]
    private static partial uint GetIfEntry2(IfRow* row);
}
