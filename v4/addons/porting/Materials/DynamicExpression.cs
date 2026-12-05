using System.Globalization;

namespace PortingKit.Addons.Porting;

/// <summary>A Source 2 material DynamicParams expression, such as <c>return random(4,4.1)+sin(time*80)*.07;</c>.</summary>
/// <remarks>
/// <para>Half-Life: Alyx animates material parameters with these one-line expressions, evaluated every frame. Source 1 has no
/// equivalent, so a port evaluates them over time and keeps their average, or how fast they move. This reads the subset the
/// game's materials use: numbers, <c>time</c>, arithmetic, parentheses, the common HLSL intrinsics, <c>random(a, b)</c> and
/// <c>float2</c> to <c>float4</c> constructors. Values are vectors and scalars broadcast as in HLSL.</para>
/// <para>Anything else, such as a game attribute the expression reads, makes <see cref="TryParse"/> fail, and the caller keeps the
/// authored value instead.</para>
/// </remarks>
public sealed class DynamicExpression
{
    private abstract record Node;
    private sealed record Number(double Value) : Node;
    private sealed record Time : Node;
    private sealed record Negate(Node Operand) : Node;
    private sealed record Binary(char Operator, Node Left, Node Right) : Node;
    private sealed record Call(string Name, Node[] Arguments) : Node;

    private static readonly HashSet<string> Functions = new(StringComparer.Ordinal)
    {
        "sin", "cos", "tan", "abs", "frac", "floor", "ceil", "sqrt", "exp", "log", "sign", "saturate", "pow", "min", "max", "fmod", "clamp", "lerp",
        "random", "float2", "float3", "float4"
    };

    private readonly Node root;

    private DynamicExpression(Node root) => this.root = root;

    /// <summary>Parses one expression, or returns null when it uses anything outside the supported subset.</summary>
    /// <remarks>The expression is evaluated once, so a call with the wrong number of arguments or mismatched vector sizes is
    /// refused here rather than failing the port later.</remarks>
    public static DynamicExpression? TryParse(string text)
    {
        var body = text.Trim();
        if (body.StartsWith("return", StringComparison.Ordinal)) body = body["return".Length..];
        body = body.Trim().TrimEnd(';').Trim();
        try
        {
            var parser = new Parser(body);
            var node = parser.Expression();
            if (!parser.AtEnd) return null;
            var expression = new DynamicExpression(node);
            expression.Evaluate(0.0, new Random(0));
            return expression;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>The average of an expression over two minutes of play, per component, or null when it cannot be read.</summary>
    public static double[]? Mean(string text)
    {
        if (TryParse(text) is not { } expression) return null;
        const int steps = 4096;
        const double span = 120.0;
        var random = new Random(1);
        double[]? sum = null;
        for (var step = 0; step < steps; step++)
        {
            var value = expression.Evaluate((step + 0.5) * span / steps, random);
            sum ??= new double[value.Length];
            for (var i = 0; i < Math.Min(sum.Length, value.Length); i++) sum[i] += value[i];
        }
        var mean = sum!.Select(total => total / steps).ToArray();
        return mean.All(double.IsFinite) ? mean : null;
    }

    /// <summary>Evaluates at a time in seconds; <paramref name="random"/> supplies <c>random(a, b)</c>.</summary>
    public double[] Evaluate(double time, Random random) => Evaluate(root, time, random);

    private static double[] Evaluate(Node node, double time, Random random) => node switch
    {
        Number number => [number.Value],
        Time => [time],
        Negate negate => Map(Evaluate(negate.Operand, time, random), value => -value),
        Binary binary => Combine(Evaluate(binary.Left, time, random), Evaluate(binary.Right, time, random), binary.Operator switch
        {
            '+' => (a, b) => a + b,
            '-' => (a, b) => a - b,
            '*' => (a, b) => a * b,
            _ => (a, b) => a / b
        }),
        Call call => Invoke(call.Name, [.. call.Arguments.Select(argument => Evaluate(argument, time, random))], random),
        _ => throw new InvalidOperationException()
    };

    private static double[] Invoke(string name, double[][] arguments, Random random)
    {
        double[] Unary(Func<double, double> function) => arguments.Length == 1 ? Map(arguments[0], function) : throw new FormatException(name);
        double[] Pair(Func<double, double, double> function) => arguments.Length == 2 ? Combine(arguments[0], arguments[1], function) : throw new FormatException(name);
        return name switch
        {
            "sin" => Unary(Math.Sin),
            "cos" => Unary(Math.Cos),
            "tan" => Unary(Math.Tan),
            "abs" => Unary(Math.Abs),
            "frac" => Unary(value => value - Math.Floor(value)),
            "floor" => Unary(Math.Floor),
            "ceil" => Unary(Math.Ceiling),
            "sqrt" => Unary(Math.Sqrt),
            "exp" => Unary(Math.Exp),
            "log" => Unary(Math.Log),
            "sign" => Unary(value => Math.Sign(value)),
            "saturate" => Unary(value => Math.Clamp(value, 0.0, 1.0)),
            "pow" => Pair(Math.Pow),
            "min" => Pair(Math.Min),
            "max" => Pair(Math.Max),
            "fmod" => Pair((a, b) => a % b),
            "random" => Pair((low, high) => low + (high - low) * random.NextDouble()),
            "clamp" when arguments.Length == 3 => Combine(Combine(arguments[0], arguments[1], Math.Max), arguments[2], Math.Min),
            "lerp" when arguments.Length == 3 => Lerp(arguments[0], arguments[1], arguments[2]),
            "float2" or "float3" or "float4" => Construct(arguments, name[^1] - '0'),
            _ => throw new FormatException(name)
        };
    }

    private static double[] Lerp(double[] from, double[] to, double[] weight)
    {
        var size = new[] { from.Length, to.Length, weight.Length }.Max();
        return [.. Enumerable.Range(0, size).Select(index => At(from, index) + (At(to, index) - At(from, index)) * At(weight, index))];
    }

    private static double[] Construct(double[][] arguments, int size)
    {
        var values = arguments.SelectMany(argument => argument).ToArray();
        if (values.Length == 1) return [.. Enumerable.Repeat(values[0], size)];
        return values.Length == size ? values : throw new FormatException($"float{size}");
    }

    private static double At(double[] values, int index) => values.Length == 1 ? values[0] : values[index];

    private static double[] Map(double[] values, Func<double, double> function) => [.. values.Select(function)];

    private static double[] Combine(double[] left, double[] right, Func<double, double, double> function)
    {
        if (left.Length != 1 && right.Length != 1 && left.Length != right.Length) throw new FormatException("vector sizes differ");
        var size = Math.Max(left.Length, right.Length);
        return [.. Enumerable.Range(0, size).Select(index => function(At(left, index), At(right, index)))];
    }

    /// <summary>A recursive-descent reader for the expression grammar.</summary>
    private sealed class Parser(string text)
    {
        private int position;

        public bool AtEnd
        {
            get
            {
                Skip();
                return position >= text.Length;
            }
        }

        private void Skip()
        {
            while (position < text.Length && char.IsWhiteSpace(text[position])) position++;
        }

        private bool Accept(char symbol)
        {
            Skip();
            if (position >= text.Length || text[position] != symbol) return false;
            position++;
            return true;
        }

        public Node Expression()
        {
            var node = Term();
            while (true)
            {
                if (Accept('+')) node = new Binary('+', node, Term());
                else if (Accept('-')) node = new Binary('-', node, Term());
                else return node;
            }
        }

        private Node Term()
        {
            var node = Unary();
            while (true)
            {
                if (Accept('*')) node = new Binary('*', node, Unary());
                else if (Accept('/')) node = new Binary('/', node, Unary());
                else return node;
            }
        }

        private Node Unary()
        {
            if (Accept('-')) return new Negate(Unary());
            if (Accept('+')) return Unary();
            return Primary();
        }

        private Node Primary()
        {
            Skip();
            if (Accept('('))
            {
                var inner = Expression();
                return Accept(')') ? inner : throw new FormatException("missing )");
            }
            if (position >= text.Length) throw new FormatException("unexpected end");
            var start = position;
            if (char.IsDigit(text[position]) || text[position] == '.')
            {
                while (position < text.Length && (char.IsDigit(text[position]) || text[position] == '.')) position++;
                if (position < text.Length && text[position] is 'e' or 'E')
                {
                    position++;
                    if (position < text.Length && text[position] is '+' or '-') position++;
                    while (position < text.Length && char.IsDigit(text[position])) position++;
                }
                if (position < text.Length && text[position] is 'f' or 'F') position++;
                return double.TryParse(text[start..position].TrimEnd('f', 'F'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
                    ? new Number(value)
                    : throw new FormatException("bad number");
            }
            while (position < text.Length && (char.IsLetterOrDigit(text[position]) || text[position] == '_')) position++;
            var name = text[start..position];
            if (name.Length == 0) throw new FormatException("unexpected symbol");
            if (name == "time") return new Time();
            if (!Functions.Contains(name) || !Accept('(')) throw new FormatException(name);
            var arguments = new List<Node>();
            if (!Accept(')'))
            {
                do arguments.Add(Expression());
                while (Accept(','));
                if (!Accept(')')) throw new FormatException("missing )");
            }
            return new Call(name, [.. arguments]);
        }
    }
}
