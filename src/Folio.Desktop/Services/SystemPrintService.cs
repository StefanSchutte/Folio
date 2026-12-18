using System.ComponentModel;
using System.Diagnostics;
using Folio.Core.Abstractions;

namespace Folio.Desktop.Services;

public sealed class SystemPrintService : IPrintService
{
    public Task<PrintResult> PrintPdfAsync(string pdfFilePath, string jobTitle, CancellationToken cancellationToken = default)
    {
        return Task.Run(() =>
        {
            if (!File.Exists(pdfFilePath))
                return new PrintResult(false, "Printable PDF file could not be found.");

            if (OperatingSystem.IsWindows())
            {
                try
                {
                    var psi = new ProcessStartInfo(pdfFilePath)
                    {
                        UseShellExecute = true,
                        Verb = "print"
                    };
                    Process.Start(psi);
                    return new PrintResult(true, $"Sent \"{jobTitle}\" to the default printer.");
                }
                catch (Win32Exception)
                {
                    // Fallback when no default PDF print handler verb is registered (e.g. fresh Windows).
                    Process.Start(new ProcessStartInfo(pdfFilePath) { UseShellExecute = true });
                    return new PrintResult(true, $"Opened \"{jobTitle}\" in your system viewer for printing (Ctrl+P).");
                }
            }

            if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            {
                var psi = new ProcessStartInfo("lp")
                {
                    UseShellExecute = false,
                    RedirectStandardError = true
                };
                psi.ArgumentList.Add("-t");
                psi.ArgumentList.Add(jobTitle);
                psi.ArgumentList.Add(pdfFilePath);
                using var proc = Process.Start(psi);
                proc?.WaitForExit(15000);
                if (proc is { ExitCode: 0 })
                    return new PrintResult(true, $"Queued \"{jobTitle}\" via lp.");
                var err = proc?.StandardError.ReadToEnd();
                return new PrintResult(false, string.IsNullOrWhiteSpace(err) ? "Print command failed." : err.Trim());
            }

            return new PrintResult(false, "Printing is not supported on this platform.");
        }, cancellationToken);
    }
}
