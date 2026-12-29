namespace ZenPredicator;

public readonly struct PreparedMembership<TScalar> where TScalar : notnull
{
    private sealed class SetSlot(ParameterSlotValue value) : IParameterPrefix
    {
        public int SlotCount => 1;
        public ParameterSlotValue this[int index] =>
            index == 0 ? value : throw new ArgumentOutOfRangeException(nameof(index));
    }

    private readonly CompiledSqlPlan? _plan;
    private readonly IColumnMap _map;
    private readonly SqlServerTableParameter? _table;
    private readonly IParameterPrefix? _set;

    internal PreparedMembership(CompiledSqlPlan plan, in ParameterBag values, IColumnMap map, SqlServerTableParameter? table)
    {
        _plan = plan;
        _map = map;
        _table = table;
        if (plan.Shape.SlotCount == 1) return;
        var set = values[0];
        ref readonly var template = ref plan.Templates.ItemRef(0);
        var payload = ZenSqlParameterCollection.PrepareSet(template, (Array)set.Value!, plan.Dialect);
        _set = payload as IParameterPrefix ?? new SetSlot(payload is null ? set : ParameterSlotValue.From(payload));
    }

    private CompiledSqlPlan Plan => _plan ?? throw new InvalidOperationException("Prepare the membership predicate first.");

    public string Text => Plan.Text;

    public SqlPredicateResult Bind(TScalar value)
    {
        ArgumentNullException.ThrowIfNull(value);
        var values = new ParameterBag(_set, ParameterSlotValue.From(value));
        return new(Plan, values, _map, 0, 0, _table);
    }
}
