using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Folio.Archive.Core;
using Folio.Archive.Core.Services;
using Folio.Archive.UI;
using Folio.Core;
using Folio.Core.Abstractions;
using Folio.Desktop.Services;
using Folio.Desktop.Views;
using Folio.Design.Core;
using Folio.Design.Core.Services;
using Folio.Design.UI;
using Folio.Diff.Core;
using Folio.Diff.Core.Services;
using Folio.Diff.UI;
using Folio.Docs.Core;
using Folio.Docs.Core.Services;
using Folio.Docs.UI;
using Folio.Pdf.Core;
using Folio.Pdf.UI;
using Folio.Photos.Core;
using Folio.Photos.Core.Services;
using Folio.Photos.UI;
using Folio.Sheets.Core;
using Folio.Sheets.Core.Services;
using Folio.Sheets.UI;
using Folio.Slides.Core;
using Folio.Slides.Core.Services;
using Folio.Slides.UI;
using Folio.UI.Abstractions;
using Folio.UI.ViewModels;
using Folio.Writer.Core;
using Folio.Writer.Core.Services;
using Folio.Writer.UI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Folio.Desktop;

public partial class App : Application
{
    private ServiceProvider? _serviceProvider;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = new ServiceCollection();
            ConfigureServices(services);
            _serviceProvider = services.BuildServiceProvider();

            var mainWindow = new MainWindow();
            var dialogService = _serviceProvider.GetRequiredService<AvaloniaFileDialogService>();
            dialogService.AttachWindow(mainWindow);

            var viewModel = _serviceProvider.GetRequiredService<MainWindowViewModel>();
            viewModel.NewSpreadsheetFactory = sample => SheetDocumentModule.CreateNew(sample);
            viewModel.NewDocumentFactory = sample => DocDocumentModule.CreateNew(sample);
            viewModel.NewWriterFactory = sample => WriterDocumentModule.CreateNew(sample);
            viewModel.NewBookFactory = sample => sample ? WriterDocumentModule.CreateSampleBook() : WriterDocumentModule.CreateNewBook();
            viewModel.NewPhotoFactory = sample => PhotoDocumentModule.CreateNew(sample);
            viewModel.NewSlidesFactory = sample => SlideDocumentModule.CreateNew(sample);
            viewModel.NewArchiveFactory = _ => ArchiveDocumentModule.CreateSample();
            viewModel.NewDiffFactory = sample => DiffDocumentModule.CreateNew(sample);
            viewModel.NewDesignFactory = sample => DesignDocumentModule.CreateNew(sample);
            mainWindow.DataContext = viewModel;
            desktop.MainWindow = mainWindow;

            desktop.ShutdownRequested += (_, _) =>
            {
                try
                {
                    viewModel.SaveSessionState();
                    viewModel.CloseAllTabsAsync().Wait(TimeSpan.FromSeconds(3));
                }
                catch { /* ignore shutdown errors */ }
                try
                {
                    _serviceProvider?.Dispose();
                }
                catch { /* ignore shutdown errors */ }
            };

            if (desktop.Args is { Length: > 0 })
            {
                var filesToOpen = new List<string>();
                var openSampleSheet = false;
                var openSampleDoc = false;
                var openSampleWriter = false;
                var openSamplePhoto = false;
                var openSampleSlides = false;
                var openSampleArchive = false;
                var openSampleDiff = false;
                var openSampleDesign = false;
                var openSampleBook = false;
                string? initialBookTab = null;
                var openConvertHub = false;
                for (var i = 0; i < desktop.Args.Length; i++)
                {
                    var arg = desktop.Args[i];
                    if (string.Equals(arg, "--theme", StringComparison.OrdinalIgnoreCase) && i + 1 < desktop.Args.Length)
                    {
                        var theme = desktop.Args[++i];
                        viewModel.IsDarkTheme = !string.Equals(theme, "light", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (string.Equals(arg, "--convert", StringComparison.OrdinalIgnoreCase))
                    {
                        openConvertHub = true;
                    }
                    else if (string.Equals(arg, "--sample-sheet", StringComparison.OrdinalIgnoreCase))
                    {
                        openSampleSheet = true;
                    }
                    else if (string.Equals(arg, "--sample-doc", StringComparison.OrdinalIgnoreCase))
                    {
                        openSampleDoc = true;
                    }
                    else if (string.Equals(arg, "--sample-writer", StringComparison.OrdinalIgnoreCase))
                    {
                        openSampleWriter = true;
                    }
                    else if (string.Equals(arg, "--sample-photo", StringComparison.OrdinalIgnoreCase))
                    {
                        openSamplePhoto = true;
                    }
                    else if (string.Equals(arg, "--sample-slides", StringComparison.OrdinalIgnoreCase))
                    {
                        openSampleSlides = true;
                    }
                    else if (string.Equals(arg, "--sample-archive", StringComparison.OrdinalIgnoreCase))
                    {
                        openSampleArchive = true;
                    }
                    else if (string.Equals(arg, "--sample-diff", StringComparison.OrdinalIgnoreCase))
                    {
                        openSampleDiff = true;
                    }
                    else if (string.Equals(arg, "--sample-design", StringComparison.OrdinalIgnoreCase))
                    {
                        openSampleDesign = true;
                    }
                    else if (string.Equals(arg, "--sample-book", StringComparison.OrdinalIgnoreCase))
                    {
                        openSampleBook = true;
                    }
                    else if (string.Equals(arg, "--book-tab", StringComparison.OrdinalIgnoreCase) && i + 1 < desktop.Args.Length)
                    {
                        initialBookTab = desktop.Args[++i];
                    }
                    else if (File.Exists(arg))
                    {
                        filesToOpen.Add(arg);
                    }
                }

                if (openConvertHub)
                    viewModel.SelectHomeSection("Convert");

                if (filesToOpen.Count > 0 || openSampleSheet || openSampleDoc || openSampleWriter || openSamplePhoto || openSampleSlides || openSampleArchive || openSampleDiff || openSampleDesign || openSampleBook)
                {
                    mainWindow.Opened += async (_, _) =>
                    {
                        if (openSampleSheet)
                            viewModel.OpenSampleSpreadsheet();
                        if (openSampleDoc)
                            viewModel.OpenSampleDocument();
                        if (openSampleWriter)
                            viewModel.OpenSampleWriterDocument();
                        if (openSampleBook)
                        {
                            viewModel.OpenSampleBook();
                            if (!string.IsNullOrWhiteSpace(initialBookTab) &&
                                viewModel.ActiveTab?.Content is Avalonia.Controls.Control { DataContext: Folio.Writer.UI.ViewModels.WriterViewModel wvm })
                            {
                                wvm.AuthorStudio?.SetTab(initialBookTab);
                            }
                        }
                        if (openSamplePhoto)
                            viewModel.OpenSamplePhoto();
                        if (openSampleSlides)
                            viewModel.OpenSampleSlides();
                        if (openSampleArchive)
                            viewModel.OpenSampleArchive();
                        if (openSampleDiff)
                            viewModel.OpenSampleDiff();
                        if (openSampleDesign)
                            viewModel.OpenSampleDesign();
                        foreach (var file in filesToOpen)
                            await viewModel.OpenFileAsync(file);
                    };
                }
            }
            else if (viewModel.RestoreSessionOnStartup)
            {
                mainWindow.Opened += async (_, _) =>
                {
                    await viewModel.RestoreSavedSessionAsync();
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static void ConfigureServices(IServiceCollection services)
    {
        services.AddLogging(builder => builder.AddConsole());

        // Core suite infrastructure
        services.AddFolioCore();
        services.AddSingleton<AvaloniaFileDialogService>();
        services.AddSingleton<IFileDialogService>(sp => sp.GetRequiredService<AvaloniaFileDialogService>());
        services.AddSingleton<IPrintService, SystemPrintService>();
        services.AddSingleton<MainWindowViewModel>();

        // Pluggable modules (decoupled via Folio.Core contracts)
        services.AddFolioPdfCore();
        services.AddFolioPdfUI(sp => path => sp.GetRequiredService<MainWindowViewModel>().OpenFileAsync(path));
        services.AddFolioSheetsCore();
        services.AddFolioSheetsUI(sp => path => sp.GetRequiredService<MainWindowViewModel>().OpenFileAsync(path));
        services.AddFolioDocsCore();
        services.AddFolioDocsUI(sp => path => sp.GetRequiredService<MainWindowViewModel>().OpenFileAsync(path));
        services.AddFolioWriterCore();
        services.AddFolioWriterUI(sp => path => sp.GetRequiredService<MainWindowViewModel>().OpenFileAsync(path));
        services.AddFolioPhotosCore();
        services.AddFolioPhotosUI(sp => path => sp.GetRequiredService<MainWindowViewModel>().OpenFileAsync(path));
        services.AddFolioSlidesCore();
        services.AddFolioSlidesUI(sp => path => sp.GetRequiredService<MainWindowViewModel>().OpenFileAsync(path));
        services.AddFolioArchiveCore();
        services.AddFolioArchiveUI(sp => path => sp.GetRequiredService<MainWindowViewModel>().OpenFileAsync(path));
        services.AddFolioDiffCore();
        services.AddFolioDiffUI(sp => path => sp.GetRequiredService<MainWindowViewModel>().OpenFileAsync(path));
        services.AddFolioDesignCore();
        services.AddFolioDesignUI(sp => path => sp.GetRequiredService<MainWindowViewModel>().OpenFileAsync(path));
    }
}
