using System.Runtime.CompilerServices;

namespace ZenPredicator;

internal readonly struct ParameterSlotValue
{
    private readonly Guid _bits;
    private readonly object? _reference;
    private delegate object? Box(Guid bits, bool provider);

    private ParameterSlotValue(object? reference) => _reference = reference;

    private ParameterSlotValue(Guid bits, Box box)
    {
        _bits = bits;
        _reference = box;
    }

    public static ParameterSlotValue From<T>(T value)
    {
        if (RuntimeHelpers.IsReferenceOrContainsReferences<T>() || Unsafe.SizeOf<T>() > 16)
            return new(value is byte[] bytes ? bytes.Clone() : value);

        Guid bits = default;
        Unsafe.As<Guid, T>(ref bits) = value;
        return new(bits, static (b, provider) =>
        {
            T item = Unsafe.As<Guid, T>(ref b);
            return provider ? ProviderValue(item) : item;
        });
    }

    public static ParameterSlotValue Collection(Array snapshot) => new(snapshot);

    public object? Value => Get(false);
    public object? Get(bool provider) => _reference is Box box ? box(_bits, provider) : _reference;

    public static object? ProviderValue<T>(T value)
    {
        if (!typeof(T).IsEnum) return value;
        return Type.GetTypeCode(typeof(T)) switch
        {
            TypeCode.Byte => Unsafe.As<T, byte>(ref value),
            TypeCode.SByte => Unsafe.As<T, sbyte>(ref value),
            TypeCode.Int16 => Unsafe.As<T, short>(ref value),
            TypeCode.UInt16 => Unsafe.As<T, ushort>(ref value),
            TypeCode.Int32 => Unsafe.As<T, int>(ref value),
            TypeCode.UInt32 => Unsafe.As<T, uint>(ref value),
            TypeCode.Int64 => Unsafe.As<T, long>(ref value),
            TypeCode.UInt64 => Unsafe.As<T, ulong>(ref value),
            _ => throw new ZenPredicatorTranslationException("Unsupported enum storage type.")
        };
    }

    public T Read<T>() => RuntimeHelpers.IsReferenceOrContainsReferences<T>() || Unsafe.SizeOf<T>() > 16
        ? (T)_reference!
        : Unsafe.As<Guid, T>(ref Unsafe.AsRef(in _bits));
}

internal interface IParameterPrefix
{
    int SlotCount { get; }
    ParameterSlotValue this[int index] { get; }
}

internal readonly struct ParameterBag
{
    [InlineArray(8)]
    private struct Slots
    {
        private ParameterSlotValue _first;
    }

    [InlineArray(2)]
    private struct Pair
    {
        private ParameterSlotValue _first;
    }

    [InlineArray(4)]
    private struct Quad
    {
        private ParameterSlotValue _first;
    }

    private sealed class Buffer<T> where T : struct
    {
        public T Values;
    }

    private sealed class Branch(IParameterPrefix prefix, ParameterBag suffix)
    {
        public ParameterSlotValue this[int index] =>
            index < prefix.SlotCount ? prefix[index] : suffix[index - prefix.SlotCount];
    }

    private Span<ParameterSlotValue> Storage => _storage switch
    {
        Buffer<Pair> two => two.Values,
        Buffer<Quad> four => four.Values,
        Buffer<Slots> eight => eight.Values,
        _ => (ParameterSlotValue[])_storage!
    };

    private readonly ParameterSlotValue _last;
    private readonly object? _storage;

    internal object? SingleValue => _storage is null ? _last.Value : throw new InvalidOperationException();

    public ParameterBag(ParameterSlotValue single) => _last = single;

    private ParameterBag(Branch branch) => _storage = branch;

    internal ParameterBag(ParameterSlotValue[] values) => _storage = values;

    internal ParameterBag(IParameterPrefix? prefix, ParameterSlotValue last)
    {
        _storage = prefix;
        _last = last;
    }

    public ParameterBag(ParameterSlotValue lower, ParameterSlotValue upper) : this(2)
    {
        var slots = Storage;
        slots[0] = lower;
        slots[1] = upper;
    }

    private ParameterBag(int count) => _storage = count switch
    {
        2 => new Buffer<Pair>(),
        <= 4 => new Buffer<Quad>(),
        <= 8 => new Buffer<Slots>(),
        _ => new ParameterSlotValue[count]
    };

    public ParameterSlotValue this[int index]
    {
        get
        {
            if (_storage is null) return index == 0 ? _last : throw new ArgumentOutOfRangeException(nameof(index));
            if (_storage is IParameterPrefix prefix) return index == prefix.SlotCount ? _last : prefix[index];
            if (_storage is Branch branch) return branch[index];
            return Storage[index];
        }
    }

    public static ParameterBag Copy(ReadOnlySpan<object?> values)
    {
        if (values.Length == 0) return default;
        if (values.Length == 1) return new(ParameterSlotValue.From(values[0]));
        var result = new ParameterBag(values.Length);
        var slots = result.Storage;
        for (int i = 0; i < values.Length; i++) slots[i] = ParameterSlotValue.From(values[i]);
        return result;
    }

    public ParameterBag Concat(IParameterPrefix prefix, int added, in ParameterBag other)
    {
        if (added == 0) return this;
        int count = prefix.SlotCount;
        if (count == 0) return other;
        if (count + added <= 8) return added == 1 ? new(prefix, other._last) : new(new Branch(prefix, other));
        var result = new ParameterBag(checked(count + added));
        var slots = result.Storage;
        CopyTo(slots[..count]);
        other.CopyTo(slots.Slice(count, added));
        return result;
    }

    internal void CopyTo(Span<ParameterSlotValue> destination)
    {
        if (destination.Length == 1) destination[0] = _last;
        else if (_storage is IParameterPrefix or Branch)
            for (int i = 0; i < destination.Length; i++) destination[i] = this[i];
        else Storage[..destination.Length].CopyTo(destination);
    }
}
