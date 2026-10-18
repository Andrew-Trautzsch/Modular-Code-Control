namespace Mcc.Adapters;

/// <summary>The adapters available to a run, looked up by the name an instance config uses (e.g. <c>claude-code</c>).</summary>
public sealed class AdapterRegistry
{
    private readonly Dictionary<string, IAgentAdapter> _adapters = new(StringComparer.Ordinal);

    public AdapterRegistry(params IEnumerable<IAgentAdapter> adapters)
    {
        foreach (var adapter in adapters)
        {
            Register(adapter);
        }
    }

    public IReadOnlyCollection<string> Names => _adapters.Keys;

    /// <summary>Adds an adapter, replacing any existing one with the same name.</summary>
    public AdapterRegistry Register(IAgentAdapter adapter)
    {
        _adapters[adapter.Name] = adapter;
        return this;
    }

    public IAgentAdapter? Find(string name) => _adapters.GetValueOrDefault(name);
}
