using HKX2;

namespace HKSK.Engine;

/// <summary>What an expression does when it runs.</summary>
/// <param name="Target">The variable an assignment writes, or null.</param>
/// <param name="Event">The event an <c>E if C</c> form sends, or null.</param>
public readonly record struct ExpressionEffect(string? Target, string? Event);

/// <summary>
/// One of the expressions a <c>hkbEvaluateExpressionModifier</c> evaluates.
/// </summary>
/// <remarks>
/// <para>
/// The grammar is taken from the 261 distinct expressions the 49 projects
/// actually contain, not from Havok's -- see <c>NodeCensusTests.ExpressionCensus</c>.
/// Two forms appear: <c>variable = expression</c> (172) and
/// <c>Event if condition</c> (89, and the condition's parentheses are optional).
/// Seven functions are used -- <c>cond</c>, <c>fabs</c>, <c>clamp</c>, <c>max</c>,
/// <c>min</c>, <c>sind</c>, <c>cos</c> -- and the operators are
/// <c>|| &amp;&amp; ! == != &lt; &gt; &lt;= &gt;= + - * / %</c>.
/// </para>
/// <para>
/// Skyrim 1.7.104's compiler (60024) and stack evaluator (60025) define
/// precedence and arithmetic, including the additional functions not used by
/// the corpus. Unlike Havok 6.6, Skyrim compiles <c>cond</c> as operator 43.
/// </para>
/// </remarks>
public sealed class Expression
{
    private readonly Node _root;

    private Expression(Node root, ExpressionEffect effect, string text)
    {
        _root = root;
        Effect = effect;
        Text = text;
    }

    /// <summary>What running it does.</summary>
    public ExpressionEffect Effect { get; }

    /// <summary>The text it was parsed from.</summary>
    public string Text { get; }

    /// <summary>Parses one, or null when the text is not a form we know.</summary>
    public static Expression? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;

        try
        {
            return new Parser(text).ParseStatement();
        }
        catch (FormatException)
        {
            return null;
        }
    }

    // B00F90 can produce an empty token stream. B00F20 then returns
    // false without evaluating any prefix, including random operands.
    // Keep unrecognized syntax distinct from a verified compiler rejection.
    internal static Expression? ParseGuard(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            return new Parser(text).ParseGuard();
        }
        catch (MisplacedComma)
        {
            return new(new Literal(0), default, text);
        }
        catch (FormatException)
        {
            return null;
        }
    }

    internal static Expression StringGuard(string text) => new(new Literal(1), default, text);

    // B0869D ignores the result of resolving the modifier's destination.
    // The compiler still receives the right-hand side at B086BE.
    internal Expression WithoutEffect() => new(_root, default, Text);

    private sealed class MisplacedComma : FormatException;

    /// <summary>
    /// Evaluates it. For an assignment the value is written to the target and
    /// returned before destination conversion. For an event form the raw
    /// condition is returned; the modifier tests for a positive value.
    /// All operands must resolve. Random functions require
    /// an explicit <see cref="VariableSpace.RandomState"/>.
    /// </summary>
    public bool TryEvaluate(Variables variables, out float value)
    {
        value = 0f;
        uint? seed = variables.Space.RandomState;
        if (!_root.TryEvaluate(variables, out value) ||
            (Effect.Target is { } target && !variables.Assign(target, value)))
        {
            variables.Space.RandomState = seed;
            return false;
        }

        return true;
    }

    public override string ToString() => Text;

    // B00F4F and the VM's UCOMISS / JE pairs also branch on unordered.
    public static bool IsTrue(float value) => value != 0 && !float.IsNaN(value);

    internal static int Truncate(float x) => x >= int.MinValue && x < 2147483648f ? (int)x : int.MinValue;

    // ---- syntax tree -------------------------------------------------------

    private abstract class Node
    {
        public abstract bool TryEvaluate(Variables variables, out float value);
    }

    private sealed class Literal(float value) : Node
    {
        public override bool TryEvaluate(Variables variables, out float result)
        {
            result = value;
            return true;
        }
    }

    private sealed class Read(string name) : Node
    {
        public override bool TryEvaluate(Variables variables, out float result)
        {
            int at = variables.IndexOf(name);
            result = 0;
            if (at < 0) return false;
            // 60036 reads the declared width, not the whole signed word.
            switch (variables.TypeOf(at))
            {
                case VariableType.VARIABLE_TYPE_BOOL: result = variables.Bool(at) ? 1 : 0; break;
                case VariableType.VARIABLE_TYPE_INT8: result = unchecked((sbyte)variables.Word(at)); break;
                case VariableType.VARIABLE_TYPE_INT16: result = unchecked((short)variables.Word(at)); break;
                case VariableType.VARIABLE_TYPE_INT32: result = variables.Int(at); break;
                case VariableType.VARIABLE_TYPE_REAL: result = variables.Real(at); break;
                default: return false;
            }
            return true;
        }
    }

    private sealed class Unary(string op, Node operand) : Node
    {
        public override bool TryEvaluate(Variables variables, out float result)
        {
            result = 0f;
            if (!operand.TryEvaluate(variables, out float x)) return false;

            result = op switch { "!" => IsTrue(x) ? 0f : 1f, "-" => -x, _ => x };
            return true;
        }
    }

    private sealed class Binary(string op, Node left, Node right) : Node
    {
        public override bool TryEvaluate(Variables variables, out float result)
        {
            result = 0f;
            if (!left.TryEvaluate(variables, out float a)) return false;
            if (!right.TryEvaluate(variables, out float b)) return false;

            if (op == "%")
            {
                // B20A07: two CVTTSS2SI, then signed IDIV. Reject faults.
                int dividend = Truncate(a), divisor = Truncate(b);
                if (divisor == 0 || (dividend == int.MinValue && divisor == -1)) return false;
                result = dividend % divisor;
                return true;
            }

            result = op switch
            {
                "||" => IsTrue(a) || IsTrue(b) ? 1f : 0f,
                "&&" => IsTrue(a) && IsTrue(b) ? 1f : 0f,
                "==" => a == b || float.IsNaN(a) || float.IsNaN(b) ? 1f : 0f,
                "!=" => a != b && !float.IsNaN(a) && !float.IsNaN(b) ? 1f : 0f,
                "<" => a < b ? 1f : 0f,
                ">" => a > b ? 1f : 0f,
                "<=" => a <= b ? 1f : 0f,
                ">=" => a >= b ? 1f : 0f,
                "+" => a + b,
                "-" => a - b,
                "*" => a * b,
                "/" => a / b,
                _ => 0f,
            };

            return true;
        }
    }

    private sealed class Call(string name, List<Node> arguments) : Node
    {
        private const float Radians = .01745329238474369f;
        private const float Degrees = 57.295780181884766f;

        // 57396 uses a cubic on the smaller ratio, including at the origin.
        private static float Atan2(float y, float x)
        {
            float a = Math.Abs(y), b = Math.Abs(x);
            float r = Math.Min(a, b) / (Math.Max(a, b) + 1.1920928955078125e-7f);
            float angle = r - r * .12107899785f * r - r * .0935228169f * r * r;
            if (a > b) angle = MathF.PI / 2 - angle;
            if (x < 0) angle = MathF.PI - angle;
            return y < 0 ? -angle : angle;
        }

        private static float Lerp(float a, float b, float t) => a + (b - a) * t;

        private static float Cyclic(float a, float b, float t, float lo, float hi)
        {
            float distance = Math.Abs(a - b);
            if (distance <= hi - lo - distance) return Lerp(a, b, t);
            if (b < a) (a, b, t) = (b, a, 1 - t);
            float value = a - ((hi - b) + (a - lo)) * t;
            return value >= lo ? value : hi - (lo - value);
        }

        public override bool TryEvaluate(Variables variables, out float result)
        {
            result = 0f;
            // The postfix evaluator consumes every argument, even both arms of cond.
            if (arguments.Count > 5) return false;
            Span<float> values = stackalloc float[arguments.Count];
            for (int i = 0; i < arguments.Count; i++)
                if (!arguments[i].TryEvaluate(variables, out values[i])) return false;

            if ((name, values.Length) is ("rand01", 0) or ("randRange", 2))
            {
                if (variables.Space.NextRandom() is not uint state) return false;
                result = state * (1f / 4294967296f);
                if (values.Length == 2) result = Lerp(values[0], values[1], result);
                return true;
            }
            if (values.IsEmpty) return false;
            float a = values[0], b = values.Length > 1 ? values[1] : 0;
            switch (name, values.Length)
            {
                case ("fabs", 1): result = Math.Abs(a); break;
                case ("ceil", 1): result = MathF.Ceiling(a); break;
                case ("floor", 1): result = MathF.Floor(a); break;
                case ("sqrt", 1): result = MathF.Sqrt(a); break;
                case ("sqrtInverse", 1): result = 1 / MathF.Sqrt(a); break;
                case ("sign", 1): result = IsTrue(a) ? Math.Sign(a) : 0; break;
                case ("deg2rad", 1): result = a * Radians; break;
                case ("rad2deg", 1): result = a * Degrees; break;
                case ("sin", 1): result = (float)Math.Sin(a); break;
                case ("cos", 1): result = (float)Math.Cos(a); break;
                case ("sind", 1): result = (float)Math.Sin(a * Radians); break;
                case ("cosd", 1): result = (float)Math.Cos(a * Radians); break;
                case ("asin" or "asind", 1):
                    result = (float)Math.Asin(Math.Clamp(a, -1, 1));
                    if (name == "asind") result *= Degrees;
                    break;
                case ("acos" or "acosd", 1):
                    result = (float)Math.Acos(Math.Clamp(a, -1, 1));
                    if (name == "acosd") result *= Degrees;
                    break;
                case ("pow", 2): result = (float)Math.Pow(a, b); break;
                case ("atan2", 2): result = Atan2(a, b); break;
                case ("atan2d", 2): result = Atan2(a, b) * Degrees; break;
                // SSE MINSS/MAXSS choose the second operand on ties or unordered.
                case ("min", 2): result = a < b ? a : b; break;
                case ("max", 2): result = a > b ? a : b; break;
                case ("clamp", 3): result = !(a >= b) ? b : a < values[2] ? a : values[2]; break;
                case ("cond", 3): result = IsTrue(a) ? b : values[2]; break;
                case ("lerp", 3): result = Lerp(a, b, values[2]); break;
                case ("clerp", 5): result = Cyclic(a, b, values[2], values[3], values[4]); break;
                default: return false;
            }
            return true;
        }
    }

    // ---- parser ------------------------------------------------------------

    private sealed class Parser(string text)
    {
        public Expression? ParseGuard()
        {
            var value = ParseComparison();
            if (Peek(",")) throw new MisplacedComma();
            return _at == text.Length ? new Expression(value, default, text) : null;
        }

        private int _at;

        public Expression? ParseStatement()
        {
            int save = _at;
            string? name = ReadName();

            if (name is not null && Peek("==") is false && Take("="))
            {
                Node value = ParseComparison();
                SkipSpace();
                return _at == text.Length
                    ? new Expression(value, new ExpressionEffect(name, null), text)
                    : null;
            }

            _at = save;
            name = ReadName(dotted: true);

            if (name is not null && TakeWord("if"))
            {
                Node condition = ParseComparison();
                SkipSpace();
                return _at == text.Length
                    ? new Expression(condition, new ExpressionEffect(null, name), text)
                    : null;
            }

            // The third form: a bare condition, as hkbExpressionCondition carries it
            // on a transition -- "iRightHandType > 0", "(iLeftHandType != 5) && ...".
            // It writes nothing and sends nothing; its value is whether it holds.
            _at = save;
            Node bare = ParseComparison();
            SkipSpace();
            return _at == text.Length
                ? new Expression(bare, new ExpressionEffect(null, null), text)
                : null;
        }

        // 60034: logical operators share one level above all comparisons.
        private Node ParseComparison() => ParseLeft(ParseLogical, "==", "!=", "<=", ">=", "<", ">");
        private Node ParseLogical() => ParseLeft(ParseAdditive, "||", "&&");
        private Node ParseAdditive() => ParseLeft(ParseMultiplicative, "+", "-");
        private Node ParseMultiplicative() => ParseLeft(ParseUnary, "*", "/", "%");

        private Node ParseLeft(Func<Node> next, params string[] operators)
        {
            Node left = next();

            while (true)
            {
                SkipSpace();
                string? op = operators.FirstOrDefault(Take);
                if (op is null) return left;

                left = new Binary(op, left, next());
            }
        }

        private Node ParseUnary()
        {
            SkipSpace();
            if (Take("!")) return new Unary("!", ParseUnary());
            if (Take("+")) return new Unary("+", ParseUnary());
            if (Take("-")) return new Unary("-", ParseUnary());

            return ParsePrimary();
        }

        private Node ParsePrimary()
        {
            SkipSpace();

            if (Take("("))
            {
                Node inner = ParseComparison();
                SkipSpace();
                if (Peek(",")) throw new MisplacedComma();
                if (!Take(")")) throw new FormatException();

                return inner;
            }

            // A name is tried first because one may begin with digits; ReadName
            // declines a run of digits that no letter follows, which is a number.
            if (ReadName() is not { } named)
            {
                if (_at >= text.Length || (!char.IsDigit(text[_at]) && text[_at] != '.'))
                    throw new FormatException();

                int start = _at;
                while (_at < text.Length && (char.IsDigit(text[_at]) || text[_at] == '.')) _at++;

                return new Literal(float.Parse(text[start.._at],
                    System.Globalization.CultureInfo.InvariantCulture));
            }

            string name = named;
            SkipSpace();

            if (!Take("(")) return new Read(name);

            List<Node> arguments = [];
            SkipSpace();

            if (!Take(")"))
            {
                do { arguments.Add(ParseComparison()); SkipSpace(); } while (Take(","));
                if (!Take(")")) throw new FormatException();
            }

            return new Call(name, arguments);
        }

        private void SkipSpace()
        {
            while (_at < text.Length && char.IsWhiteSpace(text[_at])) _at++;
        }

        private bool Peek(string token)

        {

            SkipSpace();

            return string.CompareOrdinal(text, _at, token, 0, token.Length) == 0;

        }


        private bool Take(string token)
        {
            SkipSpace();
            if (!text.AsSpan(_at).StartsWith(token)) return false;

            _at += token.Length;
            return true;
        }

        /// <summary>Takes a word only when it is whole, so <c>ifSomething</c> is a name.</summary>
        private bool TakeWord(string word)
        {
            SkipSpace();
            if (!text.AsSpan(_at).StartsWith(word)) return false;

            int after = _at + word.Length;
            if (after < text.Length && (char.IsLetterOrDigit(text[after]) || text[after] == '_')) return false;

            _at = after;
            return true;
        }

        /// <summary>
        /// A name, or null without consuming anything. Names may begin with digits
        /// -- <c>1stPRot</c> is a real variable -- so a leading run of digits is a
        /// name when a letter or underscore follows it and a number when it does not.
        /// </summary>
        private string? ReadName(bool dotted = false)
        {
            SkipSpace();
            int start = _at, at = _at;

            while (at < text.Length && char.IsDigit(text[at])) at++;

            if (at >= text.Length || (!char.IsLetter(text[at]) && text[at] != '_')) return null;

            _at = at;
            while (_at < text.Length &&
                   (char.IsLetterOrDigit(text[_at]) || text[_at] == '_' ||
                    (dotted && text[_at] == '.'))) _at++;

            return text[start.._at];
        }
    }
}
