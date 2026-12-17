namespace MiPdf.Filters;

/// <summary>
/// A decoder for zlib and deflate data (RFC 1950, RFC 1951) that behaves as ZLibStream and DeflateStream of .NET 6+,
/// which use the zlib library: damaged data and a wrong checksum throw <see cref="InvalidDataException"/> (the output of
/// that Read is lost), data that end early, also before or within the checksum, simply end. Like zlib it is a state
/// machine that goes on until it has to write a byte and the buffer is full, and like .NET it reads the input in pieces
/// of 8 KB and returns what it decoded before it reads the next piece, so each Read returns the same bytes as in .NET.
/// Used on netstandard2.0, where DeflateStream (.NET Framework, Mono) does not verify the Adler-32 checksum of zlib data
/// and does not report all damaged data; compiled for all targets so that the tests compare it with .NET.
/// </summary>
internal sealed class InflateStream : Stream
{
    private const int WindowSize = 32768;
    private const int MaxBits = 15;
    private const int InvalidSymbol = 4095; // the symbol of bit patterns that are not a code (above all valid symbols)

    private static readonly int[] LengthBase =
        [3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258];
    private static readonly int[] LengthExtra = [0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0];
    private static readonly int[] DistanceBase =
    [
        1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145,
        8193, 12289, 16385, 24577,
    ];
    private static readonly int[] DistanceExtra = [0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13];
    private static readonly int[] CodeLengthOrder = [16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15];

    // the codes of blocks with fixed Huffman codes (RFC 1951, 3.2.6)
    private static readonly Lazy<(Table Lengths, Table Distances)> Fixed = new(() =>
    {
        var lengths = new byte[288];
        for (int i = 0; i < 288; i++) lengths[i] = (byte)(i < 144 ? 8 : i < 256 ? 9 : i < 280 ? 7 : 8);
        var distances = new byte[32];
        for (int i = 0; i < 32; i++) distances[i] = 5;
        return (Table.Build(lengths, 0, 288, TableKind.Lengths, null)!, Table.Build(distances, 0, 32, TableKind.Distances, null)!);
    });

    /// <summary>The steps, as in zlib: each one waits for the bits it needs.</summary>
    private enum Mode
    {
        Header, DictionaryId, BlockHeader, StoredLengths, Stored, TableHeader, CodeLengthCodes, CodeLengths,
        Symbol, Literal, LengthExtra, Distance, DistanceExtra, Match, Checksum, Done,
    }

    private enum TableKind { CodeLengths, Lengths, Distances }

    private readonly Stream _input;
    private readonly bool _zlib;
    private readonly bool _leaveOpen;

    // input: the piece read last, and the bits taken from it but not used yet
    private readonly byte[] _buffer = new byte[8192];
    private int _bufferPosition, _bufferLength;
    private bool _endOfInput;
    private ulong _bits;
    private int _bitCount;

    // output: the buffer of the current Read, and the last 32 KB
    private byte[] _output = [];
    private int _outputStart, _outputPosition, _outputEnd, _summed;
    private readonly byte[] _window = new byte[WindowSize];
    private int _windowPosition;
    private long _total;
    private uint _adlerA = 1, _adlerB;

    private Mode _mode;
    private bool _last;
    private int _length, _distance, _extra;
    private int _lengthCount, _distanceCount, _codeCount, _have;
    private readonly byte[] _codeLengthLengths = new byte[19];
    private readonly byte[] _lens = new byte[286 + 30];
    private Table? _codes, _lengths, _distances, _dynamicLengths, _dynamicDistances;

    /// <param name="input">The compressed data.</param>
    /// <param name="zlib">True for zlib data (header, deflate data, Adler-32), false for raw deflate data.</param>
    /// <param name="leaveOpen">True to leave <paramref name="input"/> open when this stream is disposed.</param>
    public InflateStream(Stream input, bool zlib, bool leaveOpen = false)
    {
        _input = input ?? throw new ArgumentNullException(nameof(input));
        _zlib = zlib;
        _leaveOpen = leaveOpen;
        _mode = zlib ? Mode.Header : Mode.BlockHeader;
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    /// <summary>Decodes up to <paramref name="count"/> bytes; 0 at the end of the data.</summary>
    /// <exception cref="InvalidDataException">The data are damaged.</exception>
    public override int Read(byte[] buffer, int offset, int count)
    {
        if (buffer == null) throw new ArgumentNullException(nameof(buffer));
        if (offset < 0 || count < 0 || count > buffer.Length - offset) throw new ArgumentOutOfRangeException(nameof(count));
        if (count == 0) return 0;
        _output = buffer;
        _outputStart = _outputPosition = _summed = offset;
        _outputEnd = offset + count;
        try
        {
            Run();
            UpdateAdler(_summed, _outputPosition - _summed);
            return _outputPosition - _outputStart;
        }
        finally
        {
            _output = [];
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing && !_leaveOpen) _input.Dispose();
        base.Dispose(disposing);
    }

    /// <summary>Goes on until a byte is to be written to the full buffer, the input is needed or the data end.</summary>
    private void Run()
    {
        while (true)
        {
            switch (_mode)
            {
                case Mode.Header:
                {
                    if (!Need(16)) return;
                    int cmf = Take(8), flg = Take(8);
                    if (((cmf << 8) | flg) % 31 != 0) throw Damaged("incorrect header check");
                    if ((cmf & 0x0F) != 8) throw Damaged("unknown compression method");
                    if ((cmf >> 4) > 7) throw Damaged("invalid window size");
                    _mode = (flg & 0x20) != 0 ? Mode.DictionaryId : Mode.BlockHeader;
                    break;
                }
                case Mode.DictionaryId:
                    if (!Need(32)) return;
                    throw Damaged("a preset dictionary is needed");
                case Mode.BlockHeader:
                    if (_last)
                    {
                        Take(_bitCount & 7); // to the next byte
                        _mode = _zlib ? Mode.Checksum : Mode.Done;
                        break;
                    }
                    if (!Need(3)) return;
                    _last = Take(1) == 1;
                    switch (Take(2))
                    {
                        case 0:
                            Take(_bitCount & 7);
                            _mode = Mode.StoredLengths;
                            break;
                        case 1:
                            (_lengths, _distances) = Fixed.Value;
                            _mode = Mode.Symbol;
                            break;
                        case 2:
                            _mode = Mode.TableHeader;
                            break;
                        default:
                            throw Damaged("invalid block type");
                    }
                    break;
                case Mode.StoredLengths:
                {
                    if (!Need(32)) return;
                    int length = Take(16), complement = Take(16);
                    if ((length ^ 0xFFFF) != complement) throw Damaged("invalid stored block lengths");
                    _length = length;
                    _mode = Mode.Stored;
                    break;
                }
                case Mode.Stored:
                {
                    if (_length == 0)
                    {
                        _mode = Mode.BlockHeader;
                        break;
                    }
                    if (_outputPosition == _outputEnd) return;
                    // the bits are used up here: the lengths end on a byte boundary
                    if (_bufferPosition == _bufferLength && !Refill()) return;
                    int n = Math.Min(Math.Min(_length, _outputEnd - _outputPosition), _bufferLength - _bufferPosition);
                    for (int i = 0; i < n; i++) Output(_buffer[_bufferPosition++]);
                    _length -= n;
                    break;
                }
                case Mode.TableHeader:
                    if (!Need(14)) return;
                    _lengthCount = Take(5) + 257;
                    _distanceCount = Take(5) + 1;
                    _codeCount = Take(4) + 4;
                    if (_lengthCount > 286 || _distanceCount > 30) throw Damaged("too many length or distance symbols");
                    Array.Clear(_codeLengthLengths, 0, _codeLengthLengths.Length);
                    _have = 0;
                    _mode = Mode.CodeLengthCodes;
                    break;
                case Mode.CodeLengthCodes:
                    while (_have < _codeCount)
                    {
                        if (!Need(3)) return;
                        _codeLengthLengths[CodeLengthOrder[_have++]] = (byte)Take(3);
                    }
                    _codes = Table.Build(_codeLengthLengths, 0, 19, TableKind.CodeLengths, _codes) ?? throw Damaged("invalid code lengths set");
                    _have = 0;
                    _mode = Mode.CodeLengths;
                    break;
                case Mode.CodeLengths:
                    if (!ReadCodeLengths()) return;
                    _mode = Mode.Symbol;
                    break;
                case Mode.Symbol:
                {
                    int entry = Peek(_lengths!);
                    if (entry < 0) return;
                    Take(entry & 15);
                    int symbol = entry >> 4;
                    if (symbol < 256)
                    {
                        _length = symbol;
                        _mode = Mode.Literal;
                    }
                    else if (symbol == 256) _mode = Mode.BlockHeader;
                    else if (symbol >= 286) throw Damaged("invalid literal/length code");
                    else
                    {
                        _length = LengthBase[symbol - 257];
                        _extra = LengthExtra[symbol - 257];
                        _mode = Mode.LengthExtra;
                    }
                    break;
                }
                case Mode.Literal:
                    if (_outputPosition == _outputEnd) return;
                    Output((byte)_length);
                    _mode = Mode.Symbol;
                    break;
                case Mode.LengthExtra:
                    if (!Need(_extra)) return;
                    _length += Take(_extra);
                    _mode = Mode.Distance;
                    break;
                case Mode.Distance:
                {
                    int entry = Peek(_distances!);
                    if (entry < 0) return;
                    Take(entry & 15);
                    int code = entry >> 4;
                    if (code >= 30) throw Damaged("invalid distance code");
                    _distance = DistanceBase[code];
                    _extra = DistanceExtra[code];
                    _mode = Mode.DistanceExtra;
                    break;
                }
                case Mode.DistanceExtra:
                    if (!Need(_extra)) return;
                    _distance += Take(_extra);
                    _mode = Mode.Match;
                    break;
                case Mode.Match:
                {
                    if (_outputPosition == _outputEnd) return;
                    if (_distance > _total) throw Damaged("invalid distance too far back");
                    int n = Math.Min(_length, _outputEnd - _outputPosition);
                    for (int i = 0; i < n; i++) Output(_window[(_windowPosition - _distance) & (WindowSize - 1)]);
                    _length -= n;
                    if (_length == 0) _mode = Mode.Symbol;
                    break;
                }
                case Mode.Checksum:
                {
                    if (!Need(32)) return;
                    uint expected = 0;
                    for (int i = 0; i < 4; i++) expected = (expected << 8) | (uint)Take(8);
                    UpdateAdler(_summed, _outputPosition - _summed);
                    _summed = _outputPosition;
                    if (expected != ((_adlerB << 16) | _adlerA)) throw Damaged("incorrect data check");
                    _mode = Mode.Done;
                    break;
                }
                default:
                    return;
            }
        }
    }

    /// <summary>The code lengths of a block with its own codes (RFC 1951, 3.2.7); false if the input is needed.</summary>
    private bool ReadCodeLengths()
    {
        int total = _lengthCount + _distanceCount;
        while (_have < total)
        {
            int entry = Peek(_codes!);
            if (entry < 0) return false;
            int bits = entry & 15, symbol = entry >> 4;
            if (symbol < 16)
            {
                Take(bits);
                _lens[_have++] = (byte)symbol;
                continue;
            }
            // the code and the bits after it are taken together
            int extra = symbol == 16 ? 2 : symbol == 17 ? 3 : 7;
            if (!Need(bits + extra)) return false;
            Take(bits);
            byte value = 0;
            int repeat;
            if (symbol == 16)
            {
                if (_have == 0) throw Damaged("invalid bit length repeat");
                value = _lens[_have - 1];
                repeat = 3 + Take(2);
            }
            else repeat = (symbol == 17 ? 3 : 11) + Take(extra);
            if (_have + repeat > total) throw Damaged("invalid bit length repeat");
            while (repeat-- > 0) _lens[_have++] = value;
        }
        if (_lens[256] == 0) throw Damaged("invalid code -- missing end-of-block");
        _lengths = _dynamicLengths = Table.Build(_lens, 0, _lengthCount, TableKind.Lengths, _dynamicLengths)
            ?? throw Damaged("invalid literal/lengths set");
        _distances = _dynamicDistances = Table.Build(_lens, _lengthCount, _distanceCount, TableKind.Distances, _dynamicDistances)
            ?? throw Damaged("invalid distances set");
        return true;
    }

    // ------------------------------------------------------------------ input

    /// <summary>
    /// Reads the next piece of input, as .NET does: only when this Read has no output yet (else the Read returns it
    /// first) and the data have not ended.
    /// </summary>
    private bool Refill()
    {
        if (_outputPosition > _outputStart || _endOfInput) return false;
        int n = _input.Read(_buffer, 0, _buffer.Length);
        if (n <= 0)
        {
            _endOfInput = true;
            return false;
        }
        _bufferPosition = 0;
        _bufferLength = n;
        return true;
    }

    /// <summary>Makes <paramref name="n"/> bits available, a byte at a time; false if the input is needed.</summary>
    private bool Need(int n)
    {
        while (_bitCount < n)
        {
            if (_bufferPosition == _bufferLength && !Refill()) return false;
            _bits |= (ulong)_buffer[_bufferPosition++] << _bitCount;
            _bitCount += 8;
        }
        return true;
    }

    private int Take(int n)
    {
        int value = (int)(_bits & ((1UL << n) - 1));
        _bits >>= n;
        _bitCount -= n;
        return value;
    }

    /// <summary>The table entry of the next code, without taking its bits; -1 if the input is needed.</summary>
    private int Peek(Table table)
    {
        while (true)
        {
            // the bits not there yet are 0: the entry is right once its code is complete
            int entry = table.Entries[(int)(_bits & table.Mask)];
            if ((entry & 15) <= _bitCount) return entry;
            if (!Need(_bitCount + 1)) return -1;
        }
    }

    // ------------------------------------------------------------------ output

    private void Output(byte value)
    {
        _output[_outputPosition++] = value;
        _window[_windowPosition] = value;
        _windowPosition = (_windowPosition + 1) & (WindowSize - 1);
        _total++;
    }

    private void UpdateAdler(int offset, int count)
    {
        if (!_zlib) return;
        uint a = _adlerA, b = _adlerB;
        while (count > 0)
        {
            // 5552 bytes are the most before the sums can overflow (as in zlib)
            int n = Math.Min(count, 5552);
            count -= n;
            for (int end = offset + n; offset < end; offset++)
            {
                a += _output[offset];
                b += a;
            }
            a %= 65521;
            b %= 65521;
        }
        _adlerA = a;
        _adlerB = b;
    }

    private static InvalidDataException Damaged(string reason) => new($"The compressed data are damaged: {reason}.");

    /// <summary>
    /// A canonical Huffman code (RFC 1951, 3.2.2) as a table indexed by the next bits; each entry holds the symbol and the
    /// length of its code. Built as in zlib: an over-subscribed code is an error, an incomplete one too, except a single
    /// code of length 1 for literals/lengths or distances; the bit patterns without a code are 1 bit long and decode to
    /// <see cref="InvalidSymbol"/>. Code lengths without any code decode to the length 0 (1 bit each), as in zlib.
    /// </summary>
    private sealed class Table
    {
        public int[] Entries = [];
        public ulong Mask;

        /// <param name="lengths">The code lengths of the symbols, from <paramref name="start"/> on.</param>
        /// <param name="start">The index of the length of symbol 0.</param>
        /// <param name="count">The number of symbols.</param>
        /// <param name="kind">What the code is for.</param>
        /// <param name="reuse">A table whose memory may be used again, or null.</param>
        /// <returns>The table, or null if the code lengths give no valid code.</returns>
        public static Table? Build(byte[] lengths, int start, int count, TableKind kind, Table? reuse)
        {
            var counts = new int[MaxBits + 1];
            for (int i = 0; i < count; i++) counts[lengths[start + i]]++;
            counts[0] = 0;
            int max = MaxBits;
            while (max > 0 && counts[max] == 0) max--;
            int left = 1;
            for (int bits = 1; bits <= MaxBits; bits++)
            {
                left = (left << 1) - counts[bits];
                if (left < 0) return null; // over-subscribed
            }
            if (max > 0 && left > 0 && (kind == TableKind.CodeLengths || max != 1)) return null; // incomplete

            int size = 1 << Math.Max(max, 1);
            var table = reuse != null && reuse.Entries.Length >= size ? reuse : new Table { Entries = new int[size] };
            table.Mask = (ulong)size - 1;
            int unused = ((max == 0 && kind == TableKind.CodeLengths ? 0 : InvalidSymbol) << 4) | 1;
            for (int i = 0; i < size; i++) table.Entries[i] = unused;

            var next = new int[MaxBits + 1];
            for (int bits = 1, code = 0; bits <= MaxBits; bits++)
            {
                code = (code + counts[bits - 1]) << 1;
                next[bits] = code;
            }
            for (int symbol = 0; symbol < count; symbol++)
            {
                int length = lengths[start + symbol];
                if (length == 0) continue;
                int code = next[length]++, reversed = 0;
                for (int i = 0; i < length; i++) reversed |= ((code >> i) & 1) << (length - 1 - i);
                for (int index = reversed; index < size; index += 1 << length)
                    table.Entries[index] = (symbol << 4) | length;
            }
            return table;
        }
    }
}
