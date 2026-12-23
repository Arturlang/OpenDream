using System.IO;
using SpaceWizards.Sodium;

namespace OpenDreamRuntime.Login;

/// <summary>
/// The server's key pair for logins. Password hashes depend on it, so losing it makes all of them useless.
/// </summary>
public sealed class LoginKey {
    public const string FileName = "od_login_key.txt";

    public byte[] Public { get; }
    public byte[] Secret { get; }

    public LoginKey(byte[] publicKey, byte[] secretKey) {
        var probe = new byte[] { 1, 2, 3 };
        if (publicKey.Length != CryptoBox.PublicKeyBytes || secretKey.Length != CryptoBox.SecretKeyBytes ||
            CryptoBox.SealOpen(CryptoBox.Seal(probe, publicKey), publicKey, secretKey) == null)
            throw new InvalidDataException("It holds no key pair");
        Public = publicKey;
        Secret = secretKey;
    }

    public static LoginKey Create() {
        var publicKey = new byte[CryptoBox.PublicKeyBytes];
        var secretKey = new byte[CryptoBox.SecretKeyBytes];
        CryptoBox.KeyPair(publicKey, secretKey);
        return new LoginKey(publicKey, secretKey);
    }

    /// <summary>Throws if the file is unreadable, since replacing the key would break every stored password</summary>
    public static LoginKey LoadOrCreate(string path) {
        if (File.Exists(path)) {
            var lines = File.ReadAllLines(path);
            if (lines.Length < 3)
                throw new InvalidDataException("It holds no key pair");
            return new LoginKey(Convert.FromBase64String(lines[1]), Convert.FromBase64String(lines[2]));
        }

        if (Path.GetDirectoryName(path) is { Length: > 0 } directory)
            Directory.CreateDirectory(directory);

        var key = Create();
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var writer = new StreamWriter(path, options);
        writer.WriteLine("OpenDream login key: public, secret. Keep it secret, and back it up with the accounts.");
        writer.WriteLine(Convert.ToBase64String(key.Public));
        writer.WriteLine(Convert.ToBase64String(key.Secret));
        return key;
    }
}
