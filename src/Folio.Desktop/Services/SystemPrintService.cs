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
                    using var proc = Process.Start(psi);
                    return new PrintResult(true, $"Sent \"{jobTitle}\" to the default printer.");
                }
                catch (Win32Exception)
                {
                    // Fallback when no default PDF print handler verb is registered (e.g. fresh Windows).
                    using var fallback = Process.Start(new ProcessStartInfo(pdfFilePath) { UseShellExecute = true });
                    return new PrintResult(true, $"Opened \"{jobTitle}\" in your system viewer for printing (Ctrl+P).");
                }
            }

            if (OperatingSystem.IsMacOS())
            {
                try
                {
                    // Open in macOS Preview so users get the full native Print Sheet (⌘P: printer choice, copies, duplex, Save as PDF)
                    // instead of blindly firing lp or failing when no default CUPS printer is configured.
                    var openPsi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
                    openPsi.ArgumentList.Add("-a");
                    openPsi.ArgumentList.Add("Preview");
                    openPsi.ArgumentList.Add(pdfFilePath);
                    using var proc = Process.Start(openPsi);
                    return new PrintResult(true, $"Opened \"{jobTitle}\" in Preview — press ⌘P to print.");
                }
                catch
                {
                    try
                    {
                        var fallbackPsi = new ProcessStartInfo("/usr/bin/open") { UseShellExecute = false };
                        fallbackPsi.ArgumentList.Add(pdfFilePath);
                        using var proc = Process.Start(fallbackPsi);
                        return new PrintResult(true, $"Opened \"{jobTitle}\" in your default PDF viewer — press ⌘P to print.");
                    }
                    catch (Exception ex)
                    {
                        return new PrintResult(false, $"Could not open \"{jobTitle}\" for printing: {ex.Message}");
                    }
                }
            }

            if (OperatingSystem.IsLinux())
            {
                try
                {
                    var psi = new ProcessStartInfo("lp")
                    {
                        UseShellExecute = false,
                        RedirectStandardError = true
                    };
                    psi.ArgumentList.Add("-t");
                    psi.ArgumentList.Add(jobTitle);
                    psi.ArgumentList.Add("--");
                    psi.ArgumentList.Add(pdfFilePath);

                    using var proc = Process.Start(psi);
                    if (proc is null)
                        return new PrintResult(false, "Could not launch lp print utility.");

                    var stderrTask = proc.StandardError.ReadToEndAsync(cancellationToken);
                    if (!proc.WaitForExit(15000))
                    {
                        try { proc.Kill(entireProcessTree: true); } catch { /* ignore */ }
                        return new PrintResult(false, "Print command (lp) timed out after 15 seconds.");
                    }

                    if (proc.ExitCode == 0)
                        return new PrintResult(true, $"Queued \"{jobTitle}\" via lp.");

                    // Fall back to system viewer if lp failed (e.g. no default destination configured).
                    var err = stderrTask.GetAwaiter().GetResult();
                    try
                    {
                        var openPsi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                        openPsi.ArgumentList.Add(pdfFilePath);
                        using var fallback = Process.Start(openPsi);
                        return new PrintResult(true, $"Opened \"{jobTitle}\" in system viewer for printing.");
                    }
                    catch
                    {
                        return new PrintResult(false, string.IsNullOrWhiteSpace(err) ? "Print command failed." : err.Trim());
                    }
                }
                catch (Win32Exception)
                {
                    try
                    {
                        var openPsi = new ProcessStartInfo("xdg-open") { UseShellExecute = false };
                        openPsi.ArgumentList.Add(pdfFilePath);
                        using var fallback = Process.Start(openPsi);
                        return new PrintResult(true, $"CUPS lp not found — opened \"{jobTitle}\" in system viewer for printing.");
                    }
                    catch (Exception ex)
                    {
                        return new PrintResult(false, $"No print spooler (lp) or system viewer available: {ex.Message}");
                    }
                }
            }

            return new PrintResult(false, "Printing is not supported on this platform.");
        }, cancellationToken);
    }
}
