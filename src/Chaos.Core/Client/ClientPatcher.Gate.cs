using System.Text;

namespace Chaos.Client;

public static partial class ClientPatcher
{
    // The version the client sends at the gate.
    internal const uint GateVersionVa = 0x7101E0;
    internal const string RetailGateVersion = "Ver.060110.00";
    internal const string GateVersion = "Ver.060110.01";

    internal static readonly SitePatch[] GateVersionSites =
    [
        new("gate version", GateVersionVa, Encoding.ASCII.GetBytes(RetailGateVersion), Encoding.ASCII.GetBytes(GateVersion)),
    ];

    internal static void SetGateVersion(PeImage image) => PatchSites(image, GateVersionSites);
}
