namespace MiPdf.Text.Shaping;

/// <summary>
/// Regular expressions of a small syntax - characters, character classes <c>[abc]</c>, groups <c>(?:...)</c>,
/// alternatives <c>|</c> and the quantifiers <c>?</c>, <c>*</c> and <c>+</c> - as one automaton, which reads a text
/// once and says which of the expressions match each of its beginnings as a whole. The time is linear in the length of
/// the text: a backtracking engine takes exponential time for some texts and the syllable grammar of
/// <see cref="IndicShaper"/>, and netstandard2.0's Regex has no RegexOptions.NonBacktracking.
/// </summary>
/// <remarks>
/// The expressions become one nondeterministic automaton (Thompson's construction). Its sets of states become the
/// states of a deterministic automaton when a text first leads to them, so that a character is then one table look-up;
/// beyond <c>maxStates</c> sets the automaton works them out for each character without keeping them. Safe for use
/// from several threads.
/// </remarks>
internal sealed class PatternAutomaton
{
    private const string Special = "\\.^$()[]{}|?*+";

    // per state of the nondeterministic automaton: the characters it reads (null: none) and the state it then goes
    // to, the states it reaches without reading, and the expression it accepts (-1: none)
    private readonly List<string?> _reads = new();
    private readonly List<int> _next = new();
    private readonly List<List<int>> _free = new();
    private readonly List<int> _accepts = new();

    // the characters the expressions read, by the class of those read by the same states, and a character of each
    private readonly Dictionary<char, int> _classOf = new();
    private readonly List<char> _members = new();

    private readonly object _lock = new();
    private readonly Dictionary<int[], Set> _sets = new(new SetComparer());
    private readonly int _maxStates;
    private readonly Set _start, _dead;
    private readonly int[] _marks;
    private int _generation;

    /// <summary>The automaton of the expressions; <see cref="ArgumentException"/> for a syntax it does not know.</summary>
    public PatternAutomaton(IReadOnlyList<string> patterns, int maxStates = 4096)
    {
        int start = NewState();
        for (int p = 0; p < patterns.Count; p++)
        {
            string pattern = patterns[p];
            int position = 0;
            var (first, end) = ParseAlternatives(pattern, ref position);
            if (position < pattern.Length) throw new ArgumentException($"Unexpected '{pattern[position]}' at {position} of '{pattern}'.", nameof(patterns));
            _free[start].Add(first);
            _accepts[end] = p;
        }

        var classes = new Dictionary<string, int>();
        foreach (char c in _reads.Where(r => r != null).SelectMany(r => r!).Distinct())
        {
            string readers = string.Join(",", Enumerable.Range(0, _reads.Count).Where(s => _reads[s]?.IndexOf(c) >= 0));
            if (!classes.TryGetValue(readers, out int k))
            {
                classes.Add(readers, k = _members.Count);
                _members.Add(c);
            }
            _classOf.Add(c, k);
        }

        _maxStates = maxStates;
        _marks = new int[_reads.Count];
        _dead = new Set(this, []) { Kept = true };
        lock (_lock) _start = Closure([start]);
    }

    /// <summary>
    /// The longest beginning of <paramref name="text"/> (not empty) that one of the expressions matches as a whole, and
    /// the first expression that does; (0, -1) if there is none.
    /// </summary>
    public (int Length, int Pattern) LongestMatch(ReadOnlySpan<char> text)
    {
        (int, int) best = (0, -1);
        var set = _start;
        for (int i = 0; i < text.Length && (set = Read(set, text[i])) != _dead; i++)
            if (set.First >= 0) best = (i + 1, set.First);
        return best;
    }

    /// <summary>Whether expression <paramref name="pattern"/> matches <paramref name="text"/> as a whole.</summary>
    public bool IsMatch(int pattern, ReadOnlySpan<char> text)
    {
        var set = _start;
        foreach (char c in text)
            if ((set = Read(set, c)) == _dead) return false;
        return Array.IndexOf(set.Accepted, pattern) >= 0;
    }

    /// <summary>The states after reading a character in those of the set.</summary>
    private Set Read(Set set, char c)
    {
        if (!_classOf.TryGetValue(c, out int k)) return _dead;
        return Volatile.Read(ref set.Next[k]) ?? Follow(set, k);
    }

    private Set Follow(Set set, int k)
    {
        lock (_lock)
        {
            if (set.Next[k] is { } known) return known;
            char c = _members[k];
            var states = new List<int>();
            foreach (int state in set.States)
                if (_reads[state] is { } reads && reads.IndexOf(c) >= 0) states.Add(_next[state]);
            var next = states.Count == 0 ? _dead : Closure(states);
            if (next.Kept) Volatile.Write(ref set.Next[k], next);
            return next;
        }
    }

    /// <summary>The set of the states and those they reach without reading, kept if there is room (under the lock).</summary>
    private Set Closure(List<int> states)
    {
        _generation++;
        var pending = new Stack<int>(states);
        var closure = new List<int>();
        while (pending.Count > 0)
        {
            int s = pending.Pop();
            if (_marks[s] == _generation) continue;
            _marks[s] = _generation;
            closure.Add(s);
            foreach (int t in _free[s]) pending.Push(t);
        }
        var key = closure.ToArray();
        Array.Sort(key);
        if (_sets.TryGetValue(key, out var known)) return known;
        var set = new Set(this, key);
        if (_sets.Count < _maxStates)
        {
            set.Kept = true;
            _sets.Add(key, set);
        }
        return set;
    }

    /// <summary>A set of states of the nondeterministic automaton: a state of the deterministic one.</summary>
    private sealed class Set
    {
        public Set(PatternAutomaton automaton, int[] states)
        {
            States = states;
            Accepted = states.Select(s => automaton._accepts[s]).Where(p => p >= 0).Distinct().OrderBy(p => p).ToArray();
            First = Accepted.Length > 0 ? Accepted[0] : -1;
            Next = new Set?[automaton._members.Count];
        }

        public int[] States { get; }
        public int[] Accepted { get; }
        public int First { get; }

        /// <summary>The set after a character of each class, once known (written under the lock).</summary>
        public Set?[] Next { get; }

        public bool Kept { get; set; }
    }

    private sealed class SetComparer : IEqualityComparer<int[]>
    {
        public bool Equals(int[]? x, int[]? y) => x.AsSpan().SequenceEqual(y);

        public int GetHashCode(int[] states)
        {
            int hash = states.Length;
            foreach (int s in states) hash = hash * 31 + s;
            return hash;
        }
    }

    private int NewState()
    {
        _reads.Add(null);
        _next.Add(-1);
        _free.Add(new List<int>());
        _accepts.Add(-1);
        return _reads.Count - 1;
    }

    private (int Start, int End) ParseAlternatives(string pattern, ref int position)
    {
        var first = ParseSequence(pattern, ref position);
        if (position >= pattern.Length || pattern[position] != '|') return first;
        int start = NewState(), end = NewState();
        _free[start].Add(first.Start);
        _free[first.End].Add(end);
        while (position < pattern.Length && pattern[position] == '|')
        {
            position++;
            var alternative = ParseSequence(pattern, ref position);
            _free[start].Add(alternative.Start);
            _free[alternative.End].Add(end);
        }
        return (start, end);
    }

    private (int Start, int End) ParseSequence(string pattern, ref int position)
    {
        int start = NewState(), end = start;
        while (position < pattern.Length && pattern[position] != '|' && pattern[position] != ')')
        {
            var item = ParseRepetition(pattern, ref position);
            _free[end].Add(item.Start);
            end = item.End;
        }
        return (start, end);
    }

    private (int Start, int End) ParseRepetition(string pattern, ref int position)
    {
        var item = ParseAtom(pattern, ref position);
        while (position < pattern.Length && (pattern[position] == '?' || pattern[position] == '*' || pattern[position] == '+'))
        {
            char quantifier = pattern[position++];
            int start = NewState(), end = NewState();
            _free[start].Add(item.Start);
            _free[item.End].Add(end);
            if (quantifier != '+') _free[start].Add(end);            // ? and *: also none
            if (quantifier != '?') _free[item.End].Add(item.Start);  // * and +: also again
            item = (start, end);
        }
        return item;
    }

    private (int Start, int End) ParseAtom(string pattern, ref int position)
    {
        char c = pattern[position];
        string reads;
        if (c == '(')
        {
            if (string.CompareOrdinal(pattern, position, "(?:", 0, 3) != 0)
                throw new ArgumentException($"Only groups (?:...) are supported, at {position} of '{pattern}'.", nameof(pattern));
            position += 3;
            var group = ParseAlternatives(pattern, ref position);
            if (position >= pattern.Length || pattern[position] != ')') throw new ArgumentException($"Missing ')' in '{pattern}'.", nameof(pattern));
            position++;
            return group;
        }
        if (c == '[')
        {
            int close = pattern.IndexOf(']', position + 1);
            reads = close > position + 1 ? pattern.Substring(position + 1, close - position - 1) : "";
            if (reads.Length == 0 || reads.Any(r => Special.IndexOf(r) >= 0 || r == '-'))
                throw new ArgumentException($"Only classes of plain characters are supported, at {position} of '{pattern}'.", nameof(pattern));
            position = close + 1;
        }
        else
        {
            if (Special.IndexOf(c) >= 0) throw new ArgumentException($"Unsupported '{c}' at {position} of '{pattern}'.", nameof(pattern));
            reads = c.ToString();
            position++;
        }
        int from = NewState(), to = NewState();
        _reads[from] = reads;
        _next[from] = to;
        return (from, to);
    }
}
