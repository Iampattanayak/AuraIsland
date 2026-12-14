using AuraIsland.Core.Modules;
using AuraIsland.Rendering;

namespace AuraIsland.Modules;

/// <summary>
/// Manages registered IIslandModule plugins and resolves the highest-priority active module and renderer.
/// </summary>
public sealed class ModuleRegistry
{
    private readonly List<IIslandModule> _modules;
    private readonly Dictionary<string, ISkiaIslandModuleRenderer> _renderers;

    public ModuleRegistry(IEnumerable<IIslandModule> modules, IEnumerable<ISkiaIslandModuleRenderer> renderers)
    {
        _modules = modules.OrderByDescending(m => m.Priority).ToList();
        _renderers = renderers.ToDictionary(r => r.ModuleId, StringComparer.OrdinalIgnoreCase);
    }

    public IReadOnlyList<IIslandModule> Modules => _modules;

    public async Task InitializeAllAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        foreach (IIslandModule module in _modules)
        {
            await module.InitializeAsync(services, cancellationToken);
        }
    }

    public IIslandModule? ResolveActiveModule(string? preferredModuleId = null, bool requireActiveContentForPreferred = true)
    {
        if (!string.IsNullOrWhiteSpace(preferredModuleId))
        {
            IIslandModule? preferred = _modules.FirstOrDefault(m =>
                string.Equals(m.Id, preferredModuleId, StringComparison.OrdinalIgnoreCase) &&
                m.IsEnabled &&
                (!requireActiveContentForPreferred || m.HasActiveContent));
            if (preferred is not null)
            {
                return preferred;
            }
        }

        return _modules.FirstOrDefault(m => m.IsEnabled && m.HasActiveContent);
    }

    public ISkiaIslandModuleRenderer? ResolveRenderer(IIslandModule? module)
    {
        if (module is null)
        {
            return null;
        }

        return _renderers.TryGetValue(module.Id, out ISkiaIslandModuleRenderer? renderer)
            ? renderer
            : null;
    }
}
