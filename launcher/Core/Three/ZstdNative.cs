using XC2.Core;
using System.Runtime.InteropServices;

namespace XC3.Core;

/// <summary>
/// Binding nativo fino para libzstd.dll (descompressão de bloco único e em fluxo).
/// Descoberta independente de qualquer diretório do projeto XC2.
/// </summary>
public sealed class ZstdNative
{
    [StructLayout(LayoutKind.Sequential)]
    public struct ZstdInBuffer
    {
        public IntPtr Src;
        public nuint Size;
        public nuint Pos;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct ZstdOutBuffer
    {
        public IntPtr Dst;
        public nuint Size;
        public nuint Pos;
    }

    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nuint DecompressFn(byte[] dst, nuint dstCap, byte[] src, nuint srcSize);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr CreateDStreamFn();
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nuint FreeDStreamFn(IntPtr dctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nuint InitDStreamFn(IntPtr dctx);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate nuint DecompressStreamFn(IntPtr dctx, ref ZstdOutBuffer output, ref ZstdInBuffer input);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate uint IsErrorFn(nuint code);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
    delegate IntPtr GetErrorNameFn(nuint code);

    readonly DecompressFn fnDecompress;
    readonly CreateDStreamFn fnCreateDStream;
    readonly FreeDStreamFn fnFreeDStream;
    readonly InitDStreamFn fnInitDStream;
    readonly DecompressStreamFn fnDecompressStream;
    readonly IsErrorFn fnIsError;
    readonly GetErrorNameFn? fnGetErrorName;

    public string LibraryPath { get; }

    ZstdNative(IntPtr handle, string path)
    {
        LibraryPath = path;
        fnDecompress = Marshal.GetDelegateForFunctionPointer<DecompressFn>(NativeLibrary.GetExport(handle, "ZSTD_decompress"));
        fnCreateDStream = Marshal.GetDelegateForFunctionPointer<CreateDStreamFn>(NativeLibrary.GetExport(handle, "ZSTD_createDStream"));
        fnFreeDStream = Marshal.GetDelegateForFunctionPointer<FreeDStreamFn>(NativeLibrary.GetExport(handle, "ZSTD_freeDStream"));
        fnInitDStream = Marshal.GetDelegateForFunctionPointer<InitDStreamFn>(NativeLibrary.GetExport(handle, "ZSTD_initDStream"));
        fnDecompressStream = Marshal.GetDelegateForFunctionPointer<DecompressStreamFn>(NativeLibrary.GetExport(handle, "ZSTD_decompressStream"));
        fnIsError = Marshal.GetDelegateForFunctionPointer<IsErrorFn>(NativeLibrary.GetExport(handle, "ZSTD_isError"));
        if (NativeLibrary.TryGetExport(handle, "ZSTD_getErrorName", out IntPtr errPtr))
            fnGetErrorName = Marshal.GetDelegateForFunctionPointer<GetErrorNameFn>(errPtr);
    }

    public nuint Decompress(byte[] dst, byte[] src) => fnDecompress(dst, (nuint)dst.Length, src, (nuint)src.Length);
    public IntPtr CreateDStream() => fnCreateDStream();
    public void FreeDStream(IntPtr dctx) => fnFreeDStream(dctx);
    public void InitDStream(IntPtr dctx) => fnInitDStream(dctx);
    public nuint DecompressStream(IntPtr dctx, ref ZstdOutBuffer o, ref ZstdInBuffer i) => fnDecompressStream(dctx, ref o, ref i);
    public bool IsError(nuint code) => fnIsError(code) != 0;

    public string GetErrorName(nuint code)
    {
        if (fnGetErrorName == null) return $"code={code}";
        IntPtr ptr = fnGetErrorName(code);
        return ptr == IntPtr.Zero ? $"code={code}" : (Marshal.PtrToStringUTF8(ptr) ?? $"code={code}");
    }

    public static ZstdNative? TryLoad(IEnumerable<string>? extraSearchDirs = null)
    {
        var candidates = new List<string>();

        string? envFile = Environment.GetEnvironmentVariable("XC3_ZSTD_PATH");
        if (!string.IsNullOrWhiteSpace(envFile))
            candidates.Add(envFile);

        string? envRuntime = Environment.GetEnvironmentVariable("XC3_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(envRuntime))
            candidates.Add(Path.Combine(envRuntime, PlatformFiles.Zstd));

        if (extraSearchDirs != null)
        {
            foreach (var dir in extraSearchDirs)
            {
                if (!string.IsNullOrWhiteSpace(dir))
                    candidates.Add(Path.Combine(dir, PlatformFiles.Zstd));
            }
        }

        candidates.Add(Path.Combine(AppContext.BaseDirectory, PlatformFiles.Zstd));
        candidates.Add(Path.Combine(AppContext.BaseDirectory, "runtime", PlatformFiles.Zstd));

        // Caminhos padrão de toolchains locais (MSYS2 / Strawberry Perl do bootstrap)
        string userProfile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(userProfile))
        {
            candidates.Add(Path.Combine(userProfile, "msys64", "mingw64", "bin", "libzstd.dll"));
            candidates.Add(Path.Combine(userProfile, "msys64", "clang64", "bin", "libzstd.dll"));
            candidates.Add(Path.Combine(userProfile, "msys64", "ucrt64", "bin", "libzstd.dll"));
        }

        candidates.Add(@"C:\msys64\mingw64\bin\libzstd.dll");
        candidates.Add(@"C:\msys64\clang64\bin\libzstd.dll");
        candidates.Add(@"C:\msys64\ucrt64\bin\libzstd.dll");
        candidates.Add(PlatformFiles.Zstd);

        foreach (var cand in candidates.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (cand != PlatformFiles.Zstd && !File.Exists(cand)) continue;
            if (NativeLibrary.TryLoad(cand, out IntPtr handle))
            {
                try
                {
                    return new ZstdNative(handle, cand);
                }
                catch
                {
                    NativeLibrary.Free(handle);
                }
            }
        }

        return null;
    }
}
