namespace XC3.Core;

/// <summary>
/// Especificação versionada do pacote suportado de Xenoblade Chronicles 3 – Nintendo Switch 2 Edition.
/// Mantém isoladas as regras específicas do XC3 sem acoplar código de outros títulos.
/// </summary>
public static class Xc3GameSpec
{
    public const ulong ProgramTitleId = 0x040074F013262001UL;
    public const string ProgramTitleIdHex = "040074F013262001";
    public const string ExpectedDisplayVersion = "3.0.0";
    public const string ExpectedProgramRoot = "program/1";

    public const ulong Switch1AddonBaseId = 0x010074F013263000UL;
    public const ulong Switch2AddonBaseId = 0x040074F013263000UL;

    /// <summary>
    /// No XC3 Switch 2 Edition, program/1/romfs contém apenas dummy.bin (5 B).
    /// Todo o conteúdo principal (bf3.arh, bf3.ard e patches de expansão) está no Add-On de índice lógico 9.
    /// </summary>
    public const uint BaseContentAddonIndex = 9;
    public const ulong BaseContentAddonTitleId = Switch1AddonBaseId + BaseContentAddonIndex; // 010074F013263009

    public static readonly uint[] KnownDlcIndices = [1, 2, 3, 4];

    public static readonly string[] RequiredNsoModules =
    [
        "main",
        "rtld",
        "sdk",
        "subsdk0",
        "subsdk1",
        "subsdk2",
        "subsdk3"
    ];

    public static readonly HashSet<string> HostBypassModules = new(StringComparer.OrdinalIgnoreCase)
    {
        "subsdk1",
        "subsdk2"
    };

    public static readonly string[] RequiredIndex9Files =
    [
        "romfs/bf3.arh",
        "romfs/bf3.ard"
    ];

    public static bool TryComputeAddonIndex(ulong programTitleId, ulong dataId, out uint logicalIndex)
    {
        ulong nativeBase = (programTitleId & ~0xFFFUL) + 0x1000UL;
        if (dataId >= nativeBase && dataId - nativeBase < 0x1000UL)
        {
            logicalIndex = checked((uint)(dataId - nativeBase));
            return true;
        }

        if ((programTitleId >> 56) == 0x04UL)
        {
            ulong sw1Base = (((programTitleId & 0x00FFFFFFFFFFFFFFUL) | 0x0100000000000000UL) & ~0xFFFUL) + 0x1000UL;
            if (dataId >= sw1Base && dataId - sw1Base < 0x1000UL)
            {
                logicalIndex = checked((uint)(dataId - sw1Base));
                return true;
            }
        }

        logicalIndex = 0;
        return false;
    }

    public static string ClassifyAddonRole(uint logicalIndex) =>
        logicalIndex == BaseContentAddonIndex
            ? "base_content_index9"
            : "dlc";
}
