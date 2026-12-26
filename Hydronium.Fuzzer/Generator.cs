namespace Hydronium.Fuzzer;

/// Builds a random but valid Luau program from a seed. The shapes are the ones documented in
/// the Luau syntax guide that stress lowering: generalized iteration, `continue` and `break`
/// at several nestings, compound assignments, if-expressions, shadowing declarations, and
/// closures that capture (and mutate) the locals around them.
internal sealed class Generator(Random random)
{
    private const int MaxDepth = 3;
    private const int MaxTables = 3;
    private const int MaxFields = 3;

    private static readonly string[] Steps = ["1", "-1", "2", "-2"];

    private readonly List<string> _visible = [];
    private readonly List<string> _tables = [];
    private readonly List<string> _functions = [];
    private int _declared;
    private int _tablesDeclared;
    private int _functionsDeclared;

    public string Program()
    {
        var lines = new List<string>();

        int locals = random.Next(1, 4);

        for (int i = 0; i < locals; i++)
        {
            lines.Add($"local {Declare("l")} = {Number()}");
        }

        lines.Add($"local {DeclareTable()} = {{ {Number()}, {StringExpression()}, extra = {Value()} }}");
        Statements(lines, depth: 0, inLoop: false, indent: 0, scope: false);

        lines.Add($"return {Value()}, #{Table()}");

        return string.Join("\n", lines) + "\n";
    }

    private void Statements(List<string> lines, int depth, bool inLoop, int indent, bool scope = true)
    {
        int mark = _visible.Count;
        int count = random.Next(1, 4);

        for (int i = 0; i < count; i++)
        {
            Statement(lines, depth, inLoop, indent);
        }

        if (scope)
        {
            _visible.RemoveRange(mark, _visible.Count - mark);
        }
    }

    private void Statement(List<string> lines, int depth, bool inLoop, int indent)
    {
        string pad = new(' ', indent * 4);
        bool leaf = depth >= MaxDepth;

        switch (random.Next(leaf ? 5 : 15))
        {
            case 0:
                lines.Add($"{pad}{Assignment()}");
                break;

            case 1:
                lines.Add($"{pad}local {Declare("v")} = {Value()}");
                break;

            case 2:
                lines.Add($"{pad}{TableAssignment()}");
                break;

            case 3:
                lines.Add($"{pad}print({Value()}, {StringExpression()})");
                break;

            case 4:
                MultipleReturns(lines, pad);
                break;

            case 5:
                If(lines, depth, inLoop, indent);
                break;

            case 6:
                NumericFor(lines, depth, indent);
                break;

            case 7:
                GenericFor(lines, depth, indent);
                break;

            case 8:
                While(lines, depth, indent);
                break;

            case 9:
                Repeat(lines, depth, indent);
                break;

            case 10:
                DoBlock(lines, depth, inLoop, indent);
                break;

            case 11:
                LocalFunction(lines, depth, indent);
                break;

            case 12:
                lines.Add(
                    $"{pad}local {Declare("v")} = if {Condition()} then {Value()} elseif {Condition()} then {Value()} else {Value()}");
                break;

            case 13:
                TableLocal(lines, indent);
                break;

            default:
                LoopControl(lines, pad, inLoop);
                break;
        }
    }

    private string Assignment()
    {
        string target = Scalar();
        string value = random.Next(6) switch
        {
            0 => $"{target} + {Value()}",
            1 => $"{target} - {Number()}",
            2 => $"{target} * {Number()}",
            3 => $"#{Table()}",
            4 => StringExpression(),
            _ => Value(),
        };

        return random.Next(3) switch
        {
            0 => $"{target} += {value}",
            1 => $"{target} = {value}",
            _ => $"{target} ..= {StringExpression()}",
        };
    }

    private string TableAssignment()
    {
        return random.Next(2) == 0
            ? $"{Table()}.{Field()} = {Value()}"
            : $"{Table()}[{Number()}] = {Value()}";
    }

    private void LoopControl(List<string> lines, string pad, bool inLoop)
    {
        if (inLoop && random.Next(2) == 0)
        {
            lines.Add(random.Next(2) == 0 ? $"{pad}break" : $"{pad}continue");
            return;
        }

        lines.Add($"{pad}{Assignment()}");
    }

    private void MultipleReturns(List<string> lines, string pad)
    {
        if (_functions.Count == 0)
        {
            lines.Add($"{pad}local {Declare("v")}, {Declare("v")} = {Number()}, {Number()}");
            return;
        }

        string function = _functions[random.Next(_functions.Count)];
        lines.Add($"{pad}local {Declare("v")}, {Declare("v")} = {function}({Number()}), {Number()}");
    }

    private void If(List<string> lines, int depth, bool inLoop, int indent)
    {
        string pad = new(' ', indent * 4);

        lines.Add($"{pad}if {Condition()} then");
        Statements(lines, depth + 1, inLoop, indent + 1);

        int elseIfs = random.Next(0, 3);

        for (int i = 0; i < elseIfs; i++)
        {
            lines.Add($"{pad}elseif {Condition()} then");
            Statements(lines, depth + 1, inLoop, indent + 1);
        }

        if (random.Next(2) == 0)
        {
            lines.Add($"{pad}else");
            Statements(lines, depth + 1, inLoop, indent + 1);
        }

        lines.Add($"{pad}end");
    }

    private void NumericFor(List<string> lines, int depth, int indent)
    {
        string pad = new(' ', indent * 4);
        int mark = _visible.Count;

        lines.Add(
            $"{pad}for {Declare("i")} = {random.Next(1, 3)}, {random.Next(2, 5)}, {Steps[random.Next(Steps.Length)]} do");
        Statements(lines, depth + 1, inLoop: true, indent + 1);
        lines.Add($"{pad}end");

        _visible.RemoveRange(mark, _visible.Count - mark);
    }

    private void GenericFor(List<string> lines, int depth, int indent)
    {
        string pad = new(' ', indent * 4);
        int mark = _visible.Count;

        // Generalized iteration, with no `pairs`/`ipairs` in sight.
        lines.Add($"{pad}for {Declare("k")}, {Declare("v")} in {Table()} do");
        Statements(lines, depth + 1, inLoop: true, indent + 1);
        lines.Add($"{pad}end");

        _visible.RemoveRange(mark, _visible.Count - mark);
    }

    private void While(List<string> lines, int depth, int indent)
    {
        string pad = new(' ', indent * 4);
        int mark = _visible.Count;
        string counter = Declare("v");

        lines.Add($"{pad}local {counter} = 0");
        lines.Add($"{pad}while {counter} < {random.Next(2, 5)} do");
        lines.Add($"{pad}    {counter} += 1");
        Statements(lines, depth + 1, inLoop: true, indent + 1);
        lines.Add($"{pad}end");

        _visible.RemoveRange(mark, _visible.Count - mark);
    }

    private void Repeat(List<string> lines, int depth, int indent)
    {
        string pad = new(' ', indent * 4);
        int mark = _visible.Count;
        string counter = Declare("v");

        lines.Add($"{pad}local {counter} = 0");
        lines.Add($"{pad}repeat");
        lines.Add($"{pad}    {counter} += 1");
        Statements(lines, depth + 1, inLoop: true, indent + 1);
        lines.Add($"{pad}until {counter} >= {random.Next(2, 4)}");

        _visible.RemoveRange(mark, _visible.Count - mark);
    }

    private void DoBlock(List<string> lines, int depth, bool inLoop, int indent)
    {
        string pad = new(' ', indent * 4);

        lines.Add($"{pad}do");

        // A declaration that shadows an outer name, which is where block scoping hurts.
        lines.Add($"{pad}    local {Declare("v")} = {Value()}");
        Statements(lines, depth + 1, inLoop, indent + 1);
        lines.Add($"{pad}end");
    }

    private void LocalFunction(List<string> lines, int depth, int indent)
    {
        string pad = new(' ', indent * 4);
        int mark = _visible.Count;
        string name = $"f{_functionsDeclared++}";
        var parameters = new List<string> { Declare("v"), Declare("v") };

        lines.Add($"{pad}local function {name}({string.Join(", ", parameters)})");
        Statements(lines, depth + 1, inLoop: false, indent + 1);
        lines.Add($"{pad}    return {Value()}");
        lines.Add($"{pad}end");

        _visible.RemoveRange(mark, _visible.Count - mark);
        _visible.Add(name);
        _functions.Add(name);
    }

    private void TableLocal(List<string> lines, int indent)
    {
        if (_tables.Count >= MaxTables)
        {
            return;
        }

        string pad = new(' ', indent * 4);

        lines.Add($"{pad}local {DeclareTable()} = {{ {Number()}, {StringExpression()}, {Field()} = {Number()} }}");
    }

    private string Condition()
    {
        return random.Next(6) switch
        {
            0 => $"{Scalar()} < {Number()}",
            1 => $"{Scalar()} == {Number()}",
            2 => $"{Scalar()} > {Scalar()}",
            3 => $"{Scalar()} ~= nil",
            4 => $"{Scalar()} > {Number()} and {Scalar()} < {Number()}",
            _ => $"not ({Scalar()} == nil)",
        };
    }

    private string Value()
    {
        return random.Next(8) switch
        {
            0 => Number(),
            1 => Scalar(),
            2 => $"{Number()} + {Number()} * {Number()}",
            3 => $"{Scalar()} + {Scalar()}",
            4 => $"{Scalar()} // {Number() + 1}",
            5 => _tables.Count > 0 ? $"#{Table()}" : $"{Scalar()} * {Number()}",
            6 => _functions.Count > 0
                ? $"{_functions[random.Next(_functions.Count)]}({Number()})"
                : $"-{Scalar()}",
            _ => $"{Number()} ^ {random.Next(1, 3)}",
        };
    }

    private string StringExpression()
    {
        return random.Next(5) switch
        {
            0 => "\"text\"",
            1 => "\"\\x41\\x42\"",
            2 => "\"line\\nbreak\"",
            3 => "[==[long ]] string]==]",
            _ => $"`value {{{Number()}}} and {{{Scalar()}}}`",
        };
    }

    private string Number()
    {
        return random.Next(0, 5).ToString();
    }

    private string Table()
    {
        return _tables[random.Next(_tables.Count)];
    }

    // A local that arithmetic and concatenation can be applied to, which the table locals are not.
    private string Scalar()
    {
        var scalars = _visible.Where(name => !_tables.Contains(name)).ToList();

        return scalars.Count == 0
            ? _visible[random.Next(_visible.Count)]
            : scalars[random.Next(scalars.Count)];
    }

    private string Field()
    {
        return $"f{random.Next(0, MaxFields)}";
    }

    private string Declare(string prefix)
    {
        string name = $"{prefix}{_declared++}";
        _visible.Add(name);

        return name;
    }

    private string DeclareTable()
    {
        string name = Declare($"t{_tablesDeclared++}_");

        _tables.Add(name);

        return name;
    }
}