using System.Diagnostics;
using System.IO.Compression;
using System.Reflection;
using System.Security.Cryptography;
using System.Runtime.InteropServices;

var noDialog = args.Contains("--no-dialog", StringComparer.Ordinal);
var forwardedArgs = args.Where(x => x != "--no-dialog").ToArray();
using var payload = Assembly.GetExecutingAssembly().GetManifestResourceStream("CodeReviewer.Payload.zip")
    ?? throw new InvalidOperationException("بستهٔ برنامه داخل فایل اجرایی پیدا نشد.");
var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
if (string.IsNullOrWhiteSpace(appData)) throw new InvalidOperationException("پوشهٔ دادهٔ کاربر در دسترس نیست.");
var root = Path.Combine(appData, "CodeReviewer");
Directory.CreateDirectory(root);
void Report(string message)
{
    Console.Error.WriteLine(message);
    File.AppendAllText(Path.Combine(root, "launcher.log"), $"{DateTimeOffset.Now:O} {message}{Environment.NewLine}");
    if (!noDialog) NativeDialog.MessageBox(IntPtr.Zero, message, "CodeReviewer — راه‌اندازی", 0x10);
}
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ConnectionStrings__CodeReviewer")))
{
    Report("اتصال SQL Server تنظیم نشده است. متغیر ConnectionStrings__CodeReviewer را برای دیتابیس CodeReviewer تنظیم کنید، سپس برنامه را دوباره اجرا کنید.");
    return 2;
}
var archive = Path.Combine(root, "payload-" + Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant() + ".zip");
payload.Position = 0;
if (!File.Exists(archive))
{
    var pending = archive + "." + Guid.NewGuid().ToString("N") + ".tmp";
    using (var output = File.Create(pending)) payload.CopyTo(output);
    File.Move(pending, archive, overwrite: true);
}
var destination = Path.Combine(root, "bundles", Path.GetFileNameWithoutExtension(archive));
var marker = Path.Combine(destination, ".ready");
if (!File.Exists(marker))
{
    Directory.CreateDirectory(destination);
    ZipFile.ExtractToDirectory(archive, destination, overwriteFiles: true);
    File.WriteAllText(marker, "ready");
}
var executable = Path.Combine(destination, "CodeReviewer.Web.exe");
if (!File.Exists(executable)) throw new FileNotFoundException("فایل وب‌اپ در بسته پیدا نشد.", executable);
var start = new ProcessStartInfo(executable) { WorkingDirectory = destination, UseShellExecute = false };
foreach (var argument in forwardedArgs) start.ArgumentList.Add(argument);
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT")))
{
    // The portable EXE defaults to an interactive, loopback-only local session.
    // Explicit Production configuration remains available for managed hosting.
    start.Environment["ASPNETCORE_ENVIRONMENT"] = "Development";
    start.Environment["DevelopmentAuthentication__Enabled"] = "true";
    if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS")))
        start.Environment["ASPNETCORE_URLS"] = "http://localhost:5000";
}
if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("Storage__DataDirectory")))
    start.Environment["Storage__DataDirectory"] = Path.Combine(root, "data");
using var child = Process.Start(start) ?? throw new InvalidOperationException("وب‌اپ اجرا نشد.");
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    if (!child.HasExited) child.Kill(entireProcessTree: true);
};
await child.WaitForExitAsync();
if (child.ExitCode != 0) Report($"وب‌اپ با کد {child.ExitCode} متوقف شد. اتصال SQL، پورت و تنظیمات محیط را بررسی کنید. گزارش launcher: {Path.Combine(root, "launcher.log")}");
return child.ExitCode;

internal static class NativeDialog
{
    [DllImport("user32.dll", EntryPoint = "MessageBoxW", CharSet = CharSet.Unicode)]
    internal static extern int MessageBox(IntPtr window, string text, string caption, uint type);
}
