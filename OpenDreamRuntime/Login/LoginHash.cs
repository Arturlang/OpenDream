using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using SpaceWizards.Sodium;
using SpaceWizards.Sodium.Interop;

namespace OpenDreamRuntime.Login;

/// <summary>Argon2id hashes of login proofs as standard text ($argon2id$v=19$m=...), made and checked by libsodium</summary>
public static class LoginHash {
    private const ulong Passes = 3;
    private const uint MemoryBytes = 64 * 1024 * 1024;
    private const int MaxText = 512;

    // Each takes 64 MB: many logins at once wait here
    private static readonly SemaphoreSlim Gate = new(2);

    // For a user the game does not know: the check takes the same time and fails
    private static readonly Lazy<string> NoAccount = new(() => Make(RandomNumberGenerator.GetBytes(32)));

    static LoginHash() {
        if (Libsodium.sodium_init() < 0)
            throw new InvalidOperationException("libsodium does not start");
    }

    public static unsafe string Make(ReadOnlySpan<byte> proof) {
        var text = new sbyte[(int)Libsodium.crypto_pwhash_strbytes()];
        fixed (sbyte* outText = text)
        fixed (byte* bytes = proof) {
            if (Libsodium.crypto_pwhash_str_alg(outText, (sbyte*)bytes, (ulong)proof.Length, Passes, MemoryBytes,
                    (int)PwHashAlgorithm.AlgArgon2Id13) != 0)
                throw new InvalidOperationException("Not enough memory to hash a login");
            return Marshal.PtrToStringAnsi((IntPtr)outText)!;
        }
    }

    /// <summary>Constant time in the proof. Null checks a hash that nothing fits, in the same time</summary>
    public static unsafe bool Verify(string? hash, ReadOnlySpan<byte> proof) {
        var known = IsHash(hash);
        fixed (byte* text = Encoding.ASCII.GetBytes((known ? hash : NoAccount.Value) + "\0"))
        fixed (byte* bytes = proof) {
            var fits = Libsodium.crypto_pwhash_str_verify((sbyte*)text, (sbyte*)bytes, (ulong)proof.Length) == 0;
            return known && fits;
        }
    }

    public static bool IsHash(string? hash) =>
        hash is { Length: <= MaxText } && hash.StartsWith("$argon2id$", StringComparison.Ordinal);

    /// <summary>Made with other costs than now: the game should store a new one</summary>
    public static unsafe bool IsOld(string hash) {
        fixed (byte* text = Encoding.ASCII.GetBytes(hash + "\0"))
            return Libsodium.crypto_pwhash_str_needs_rehash((sbyte*)text, Passes, MemoryBytes) != 0;
    }

    /// <summary>The first check must not take longer than the others</summary>
    public static void Prepare() => _ = NoAccount.Value;

    public static Task<string> MakeAsync(byte[] proof) => InTurn(() => Make(proof));

    public static Task<bool> VerifyAsync(string? hash, byte[] proof) => InTurn(() => Verify(hash, proof));

    /// <summary>A new session token: 256 random bits as text</summary>
    public static string NewToken() => Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();

    /// <summary>To store a token. A plain hash is enough for 256 random bits.</summary>
    public static string HashToken(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token))).ToLowerInvariant();

    private static async Task<T> InTurn<T>(Func<T> work) {
        await Gate.WaitAsync();
        try {
            return await Task.Run(work);
        } finally {
            Gate.Release();
        }
    }
}
