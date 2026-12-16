using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

if (args.Length != 1 || args[0] is not ("hash-password" or "hash-password-stdin" or "generate-key")) return 2;
if (args[0] == "generate-key")
{
    Console.WriteLine(Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)));
    return 0;
}

if (args[0] == "hash-password-stdin")
{
    if (!Console.IsInputRedirected) return 2;
    var password = Console.ReadLine();
    if (password is null || password.Length is < 12 or > 256) return 2;
    Console.WriteLine(HashPassword(password));
    return 0;
}

if (Console.IsInputRedirected)
{
    Console.Error.WriteLine("Use um terminal interativo para digitar a senha sem eco.");
    return 2;
}

Console.Error.Write("Senha de laboratório (mínimo 12 caracteres, sem eco): ");
var buffer = new StringBuilder();
while (true)
{
    var key = Console.ReadKey(intercept: true);
    if (key.Key == ConsoleKey.Enter) break;
    if (key.Key == ConsoleKey.Backspace)
    {
        if (buffer.Length > 0) buffer.Length--;
    }
    else if (!char.IsControl(key.KeyChar) && buffer.Length < 256)
        buffer.Append(key.KeyChar);
}
Console.Error.WriteLine();
if (buffer.Length < 12)
{
    Console.Error.WriteLine("Senha muito curta.");
    return 2;
}
Console.WriteLine(HashPassword(buffer.ToString()));
buffer.Clear();
return 0;

static string HashPassword(string password)
{
    var hasher = new PasswordHasher<string>(Options.Create(new PasswordHasherOptions { IterationCount = 210_000 }));
    return hasher.HashPassword("lab", password);
}
