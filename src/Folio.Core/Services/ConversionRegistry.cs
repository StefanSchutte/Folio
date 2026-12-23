using Folio.Core.Abstractions;

namespace Folio.Core.Services;

public sealed class ConversionRegistry : IConversionRegistry
{
    private readonly Dictionary<(string Source, string Target), IDocumentConverter> _converters = new();

    public ConversionRegistry(IEnumerable<IDocumentConverter> converters)
    {
        foreach (var converter in converters)
        {
            Register(converter);
        }
    }

    public void Register(IDocumentConverter converter)
    {
        ArgumentNullException.ThrowIfNull(converter);
        var key = (Normalize(converter.SourceExtension), Normalize(converter.TargetExtension));
        _converters[key] = converter;
    }

    public IDocumentConverter? Find(string sourceExtension, string targetExtension)
    {
        var key = (Normalize(sourceExtension), Normalize(targetExtension));
        return _converters.GetValueOrDefault(key);
    }

    public IReadOnlyList<IDocumentConverter> GetTargetsFor(string sourceExtension)
    {
        var src = Normalize(sourceExtension);
        return _converters
            .Where(kv => string.Equals(kv.Key.Source, src, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Value)
            .ToList();
    }

    public IReadOnlyList<IDocumentConverter> GetAll()
        => _converters
            .OrderBy(kv => kv.Key.Source, StringComparer.OrdinalIgnoreCase)
            .ThenBy(kv => kv.Key.Target, StringComparer.OrdinalIgnoreCase)
            .Select(kv => kv.Value)
            .ToList();

    private static string Normalize(string ext)
    {
        var trimmed = ext.Trim().ToLowerInvariant();
        return trimmed.StartsWith('.') ? trimmed : "." + trimmed;
    }
}
