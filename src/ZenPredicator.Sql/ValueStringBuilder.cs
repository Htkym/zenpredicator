using System.Buffers;

namespace ZenPredicator;

internal ref struct ValueStringBuilder(Span<char> initial)
{
    private Span<char> _buffer = initial;
    private char[]? _rented;
    private int _length;

    public void Append(scoped ReadOnlySpan<char> text)
    {
        if (_buffer.Length - _length < text.Length) Grow(text.Length);
        text.CopyTo(_buffer[_length..]);
        _length += text.Length;
    }

    public void Append(char c)
    {
        if (_buffer.Length == _length) Grow(1);
        _buffer[_length++] = c;
    }

    public void Append(int value)
    {
        if (_buffer.Length - _length < 11) Grow(11);
        value.TryFormat(_buffer[_length..], out int written, provider: System.Globalization.CultureInfo.InvariantCulture);
        _length += written;
    }

    private void Grow(int size)
    {
        var next = ArrayPool<char>.Shared.Rent(checked(Math.Max(_length + size, _buffer.Length * 2)));
        _buffer[.._length].CopyTo(next);
        Dispose();
        _buffer = _rented = next;
    }

    public override readonly string ToString() => new(_buffer[.._length]);

    public void Dispose()
    {
        if (_rented is not null)
        {
            _buffer[.._length].Clear();
            ArrayPool<char>.Shared.Return(_rented);
        }
        _rented = null;
    }
}
