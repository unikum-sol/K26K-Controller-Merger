using System.Diagnostics;
using System.Security.Cryptography;

namespace ControllerMerger.Core.Updates;

public enum UpdateVerification { Ok, WrongSize, WrongHash, WrongProduct, WrongVersion }

/// <summary>
/// Prüft die geladene EXE, bevor sie zum ersten Mal gestartet wird: Größe und SHA-256 müssen zu den Angaben des Releases
/// passen, und die EXE muss sich als dieses Programm in genau der angekündigten, neueren Version ausweisen.
/// </summary>
public static class UpdateVerifier
{
    public const string ProductName = "K26K Controller Merger";

    public static UpdateVerification Verify(string file, AppRelease release, Version current)
    {
        using (var stream = File.OpenRead(file))
        {
            if (stream.Length != release.Size) return UpdateVerification.WrongSize;
            string actual = Convert.ToHexStringLower(SHA256.HashData(stream));
            if (!string.Equals(actual, release.Sha256, StringComparison.OrdinalIgnoreCase)) return UpdateVerification.WrongHash;
        }

        var info = FileVersionInfo.GetVersionInfo(file);
        return VerifyIdentity(info.ProductName,
            new Version(info.FileMajorPart, info.FileMinorPart, info.FileBuildPart, info.FilePrivatePart), release, current);
    }

    public static UpdateVerification VerifyIdentity(string? product, Version fileVersion, AppRelease release, Version current)
    {
        if (!string.Equals(product, ProductName, StringComparison.Ordinal)) return UpdateVerification.WrongProduct;
        // Muss zum Release passen – sonst würde nach der Installation dieselbe Version immer wieder angeboten.
        if (AppVersion.Normalize(fileVersion) != release.Version) return UpdateVerification.WrongVersion;
        return UpdatePolicy.IsNewer(fileVersion, current) ? UpdateVerification.Ok : UpdateVerification.WrongVersion;
    }
}
