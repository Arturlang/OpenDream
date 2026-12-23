using System.IO;
using System.Text;
using Robust.Shared.Network;

namespace OpenDreamRuntime.Login;

/// <summary>
/// OpenDreamServer --login-hash USER [--data-dir DIR | --login-key FILE]: asks for a password and prints the hash that
/// world.od_login_hash() returns for that user. For the first accounts: the password reaches no DM code and no file.
/// </summary>
public static class LoginHashTool {
    public const string Option = "--login-hash";

    public static int Run(string[] args) {
        var user = After(args, Option);
        if (user == null || !NetLogin.IsUserValid(user)) {
            Console.Error.WriteLine($"Usage: OpenDreamServer {Option} USER [--data-dir DIR | --login-key FILE]");
            return 2;
        }

        var path = After(args, "--login-key") ??
                   Path.Combine(After(args, "--data-dir") ?? Path.Combine(AppContext.BaseDirectory, "data"), LoginKey.FileName);
        LoginKey key;
        try {
            var made = !File.Exists(path);
            key = LoginKey.LoadOrCreate(path);
            Console.Error.WriteLine($"{(made ? "New server login key" : "Server login key")}: {Path.GetFullPath(path)}");
        } catch (Exception e) {
            Console.Error.WriteLine($"Cannot use the login key {path}: {e.Message}");
            return 1;
        }

        var password = ReadPassword($"Password for {user}: ");
        if (password.Length is 0 or > NetLogin.MaxPasswordLength) {
            Console.Error.WriteLine($"A password has 1 to {NetLogin.MaxPasswordLength} characters");
            return 1;
        }

        if (!Console.IsInputRedirected && ReadPassword("Again: ") != password) {
            Console.Error.WriteLine("The passwords are not the same");
            return 1;
        }

        Console.WriteLine(LoginHash.Make(NetLogin.DeriveProof(user, password, key.Public)));
        return 0;
    }

    private static string? After(string[] args, string option) {
        var at = Array.IndexOf(args, option);
        return at >= 0 && at + 1 < args.Length ? args[at + 1] : null;
    }

    private static string ReadPassword(string prompt) {
        Console.Error.Write(prompt);
        if (Console.IsInputRedirected)
            return Console.In.ReadLine() ?? string.Empty;

        var password = new StringBuilder();
        while (true) {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) {
                Console.Error.WriteLine();
                return password.ToString();
            }

            if (key.Key == ConsoleKey.Backspace)
                password.Length = Math.Max(0, password.Length - 1);
            else if (!char.IsControl(key.KeyChar))
                password.Append(key.KeyChar);
        }
    }
}
