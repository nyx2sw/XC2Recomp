using System.Text.Json.Serialization;

namespace XC3.Core;

public enum DiagnosticSeverity
{
    Info,
    Warning,
    Error
}

public sealed record InspectionDiagnostic(
    string Code,
    DiagnosticSeverity Severity,
    string Message,
    string? Recommendation = null
);

public sealed record ModuleInspection(
    string Name,
    string NupPath,
    string InstallRelativePath,
    bool IsHostBypass,
    ulong RawBytes,
    ulong StoredBytes,
    uint Compression,
    string Sha256,
    string? BuildId,
    bool VerifiedInMemory
);

public sealed record ControlNacpInspection(
    string NupPath,
    ulong RawBytes,
    string Sha256,
    string DisplayVersion,
    string Title,
    string Publisher,
    int LanguageSlot,
    ulong AddonBaseId,
    string AddonBaseIdHex,
    ulong SaveDataOwnerId,
    string SaveDataOwnerIdHex,
    ulong PresenceGroupId,
    string PresenceGroupIdHex,
    string[] AuxiliaryControlPaths
);

public sealed record ArchiveSummary(
    string NupPath,
    ulong RawBytes,
    string Sha256
);

public sealed record VerifiedHeaderEntry(
    int NupSlot,
    string NupPath,
    ulong RawBytes,
    string Sha256,
    string? BuildId = null,
    string? DisplayVersion = null
);

public sealed record PackageInspection(
    int NupSlot,
    ulong TitleId,
    string TitleIdHex,
    byte Kind,
    uint RawVersion,
    uint RootDirIndex,
    int FileCount,
    ulong LogicalBytes,
    ulong StoredBytes,
    bool IsProgram,
    uint? LogicalAddonIndex,
    string Role,
    ArchiveSummary[] Archives
);

public sealed record MountEntry(
    string MountId,
    string Kind,
    uint? LogicalIndex,
    int NupSlot,
    ulong TitleId,
    string TitleIdHex,
    string Role,
    string SourceSubpath,
    string TargetRelativePath,
    int FileCount,
    ulong LogicalBytes,
    string[] KeyFiles
);

public sealed record MountManifest(
    string SchemaVersion,
    string SourceFileName,
    long SourceBytes,
    string TocSha256,
    ulong ProgramTitleId,
    string ProgramTitleIdHex,
    int ProgramNupSlot,
    string ProgramRoot,
    string DisplayVersion,
    string ControlNacpPath,
    string ControlNacpSha256,
    ulong NpdmProgramId,
    string NpdmProgramIdHex,
    string Title,
    string Publisher,
    ModuleInspection[] Modules,
    MountEntry[] Mounts
);

public sealed record NupInspectionReport(
    string NupPath,
    long NupFileBytes,
    string TocSha256,
    int DirectoryCount,
    int FileCount,
    int DistinctExtentCount,
    ulong TotalLogicalBytes,
    ulong EstimatedOutputBytes,
    bool ZstdAvailable,
    string? ZstdPath,
    int ProgramNupSlot,
    ulong ProgramTitleId,
    string ProgramTitleIdHex,
    string ProgramRoot,
    string? TlvVersion,
    string? TlvTitle,
    string? TlvPublisher,
    ControlNacpInspection? Control,
    ulong? NpdmProgramId,
    string? NpdmProgramIdHex,
    string? NpdmSha256,
    ModuleInspection[] Modules,
    PackageInspection[] Packages,
    MountManifest? Manifest,
    VerifiedHeaderEntry[] VerifiedHeaders,
    InspectionDiagnostic[] Diagnostics
)
{
    [JsonIgnore]
    public bool HasErrors => Diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error);

    public bool IsValidForXc3 => !HasErrors && Manifest != null;
}

public sealed record RomfsBuildResult(
    string OutputPath,
    string TitleIdHex,
    uint LogicalIndex,
    int DirCount,
    int FileCount,
    long SizeBytes,
    string Sha256Hex
);
