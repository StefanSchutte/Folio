using Folio.Core.Abstractions;

namespace Folio.Core.Services;

public interface IModuleRegistry
{
    IReadOnlyList<IDocumentModule> Modules { get; }
    IDocumentModule? FindForFile(string filePath);
    IDocumentModule? FindById(string moduleId);
    IReadOnlyList<string> GetAllSupportedExtensions();
    IReadOnlyList<SuiteCommand> GetAllModuleCommands();
}

public sealed class ModuleRegistry : IModuleRegistry
{
    private readonly List<IDocumentModule> _modules;
    private readonly Dictionary<string, IDocumentModule> _byId;

    public ModuleRegistry(IEnumerable<IDocumentModule> modules)
    {
        _modules = modules.ToList();
        _byId = _modules.ToDictionary(m => m.ModuleId, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<IDocumentModule> Modules => _modules;

    public IDocumentModule? FindForFile(string filePath)
        => _modules.FirstOrDefault(m => m.CanOpen(filePath));

    public IDocumentModule? FindById(string moduleId)
        => _byId.GetValueOrDefault(moduleId);

    public IReadOnlyList<string> GetAllSupportedExtensions()
        => _modules
            .SelectMany(m => m.SupportedExtensions)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(e => e, StringComparer.OrdinalIgnoreCase)
            .ToList();

    public IReadOnlyList<SuiteCommand> GetAllModuleCommands()
        => _modules.SelectMany(m => m.GetCommands()).ToList();
}
