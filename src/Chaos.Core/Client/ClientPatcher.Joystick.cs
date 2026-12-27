namespace Chaos.Client;

public static partial class ClientPatcher
{
    internal const uint JoystickVa = 0xB99280;
    internal const uint NoJoystickVa = 0xB930A8;

    // Looks for a joystick until a search finds none. The game looked again on every screen, and after a
    // wireless mouse or keyboard had gone to sleep Windows could write into the game's memory there.
    internal static ReadOnlySpan<byte> JoystickStub =>
    [
        0x80, 0x3D, 0xA8, 0x30, 0xB9, 0x00, 0x00,
        0x74, 0x06,
        0x89, 0xAE, 0x24, 0x02, 0x00, 0x00,

        0x8B, 0x86, 0x24, 0x02, 0x00, 0x00,
        0xC3,

        0x83, 0xBE, 0x24, 0x02, 0x00, 0x00, 0x02,
        0x75, 0x07,
        0xC6, 0x05, 0xA8, 0x30, 0xB9, 0x00, 0x01,

        0x89, 0xAE, 0x24, 0x02, 0x00, 0x00,
        0xC3,
    ];

    internal static readonly SitePatch[] JoystickSites =
    [
        new("joystick search", 0x57CEB0, "8B8624020000", "E8CBC3610090"),
        new("no joystick", 0x57CFEE, "89AE24020000", "E8A3C2610090"),
    ];

    internal static void LookForJoystickOnce(PeImage image)
    {
        RequireInChaos(image, JoystickVa, JoystickStub, "joystick search");
        EnsureOwnData(image);
        PatchSites(image, JoystickSites);
    }
}
