using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace ThixInstall.Core.Platform.Windows;

/// <summary>Asks Windows which packages of a family (MSIX) the current user has.</summary>
[SupportedOSPlatform("windows")]
internal static partial class PackageFamily
{
    private const int Success = 0;
    private const int InsufficientBuffer = 122;

    /// <summary>The full names of the installed packages of a family; empty when there is none.</summary>
    public static unsafe IReadOnlyList<string> InstalledPackages(string family)
    {
        uint count = 0, length = 0;
        if (GetPackagesByPackageFamily(family, ref count, null, ref length, null) != InsufficientBuffer || count == 0)
        {
            return [];
        }

        var names = new nint[count];
        var buffer = new char[length];
        fixed (nint* namesPointer = names)
        fixed (char* bufferPointer = buffer)
        {
            // the names point into the buffer
            return GetPackagesByPackageFamily(family, ref count, namesPointer, ref length, bufferPointer) == Success
                ? names.Take((int)count).Select(name => Marshal.PtrToStringUni(name)!).ToList()
                : [];
        }
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int GetPackagesByPackageFamily(string packageFamilyName, ref uint count, nint* packageFullNames, ref uint bufferLength, char* buffer);
}
