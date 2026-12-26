using System.Runtime.InteropServices;
using System.Runtime.Intrinsics.X86;

namespace XC2.Core;

/// <summary>The games are built for x86-64-v3 (Intel 4th generation, Xeon E5 v3, every Ryzen). Older processors stop at the
/// first instruction they do not know, without a word: say it before.</summary>
public static class CpuCheck
{
    public static string? Problem() => Problem(RuntimeInformation.ProcessArchitecture == Architecture.X64,
        ("AVX2", Avx2.IsSupported), ("FMA", Fma.IsSupported), ("BMI1", Bmi1.X64.IsSupported),
        ("BMI2", Bmi2.X64.IsSupported), ("LZCNT", Lzcnt.X64.IsSupported));

    public static string? Problem(bool x64, params (string Name, bool Has)[] needs)
    {
        var missing = string.Join(", ", needs.Where(n => !n.Has).Select(n => n.Name));
        if (x64 && missing.Length == 0) return null;
        return "Este processador não roda o jogo" + (missing.Length > 0 ? $" (falta {missing})" : "") +
            ". É preciso Intel Core de 4ª geração, Xeon E5 v3 ou AMD Ryzen, ou mais novo.";
    }

    public static void Require()
    {
        if (Problem() is { } text) throw new InvalidOperationException(text);
    }
}
