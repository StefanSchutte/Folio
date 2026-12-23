namespace Folio.Core.Abstractions;

public sealed record ConversionRequest(
    string SourcePath,
    string DestinationPath,
    string SourceExtension,
    string TargetExtension,
    IReadOnlyDictionary<string, string>? Options = null);

/// <summary>
/// Cross-suite document converter (e.g., PDF -> PNG, Sheets -> PDF, Docs -> PDF).
/// </summary>
public interface IDocumentConverter
{
    string SourceExtension { get; }
    string TargetExtension { get; }
    string DisplayName { get; }

    Task ConvertAsync(
        ConversionRequest request,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default);
}

public interface IConversionRegistry
{
    void Register(IDocumentConverter converter);
    IDocumentConverter? Find(string sourceExtension, string targetExtension);
    IReadOnlyList<IDocumentConverter> GetTargetsFor(string sourceExtension);
    IReadOnlyList<IDocumentConverter> GetAll();
}
