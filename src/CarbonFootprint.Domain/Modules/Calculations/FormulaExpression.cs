using System.Globalization;

namespace CarbonFootprint.Domain.Modules.Calculations;

/// <summary>
/// Arithmetic over declared inputs: + - * / ( ), decimal literals and input names. Evaluation is deterministic decimal
/// arithmetic; there are no functions, variables or side effects.
/// </summary>
public sealed class FormulaExpression
{
    public const int MaxLength = 500;
    private const int MaxDepth = 30;
    private readonly Node _root;

    private FormulaExpression(Node root) => _root = root;

    private abstract record Node;
    private sealed record Literal(decimal Value) : Node;
    private sealed record Input(string Name) : Node;
    private sealed record Operation(char Symbol, Node Left, Node Right) : Node;

    public static FormulaExpression Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxLength) throw new InvalidOperationException($"算式為必填，最多 {MaxLength} 個字元。");
        var parser = new Parser(text);
        return new FormulaExpression(parser.ParseAll());
    }

    /// <summary>Distinct input names in the order they appear.</summary>
    public IReadOnlyList<string> InputNames()
    {
        var names = new List<string>();
        Visit(_root);
        return names;

        void Visit(Node node)
        {
            if (node is Input input && !names.Contains(input.Name)) names.Add(input.Name);
            if (node is Operation operation) { Visit(operation.Left); Visit(operation.Right); }
        }
    }

    public decimal Evaluate(IReadOnlyDictionary<string, decimal> inputs)
    {
        try
        {
            return Evaluate(_root);
        }
        catch (DivideByZeroException)
        {
            throw new InvalidOperationException("算式出現除以零，請檢查輸入值。");
        }
        catch (OverflowException)
        {
            throw new InvalidOperationException("算式結果超出可計算範圍。");
        }

        decimal Evaluate(Node node) => node switch
        {
            Literal literal => literal.Value,
            Input input => inputs.TryGetValue(input.Name, out var value) ? value : throw new InvalidOperationException($"缺少輸入 {input.Name}。"),
            Operation { Symbol: '+' } sum => Evaluate(sum.Left) + Evaluate(sum.Right),
            Operation { Symbol: '-' } difference => Evaluate(difference.Left) - Evaluate(difference.Right),
            Operation { Symbol: '*' } product => Evaluate(product.Left) * Evaluate(product.Right),
            Operation quotient => Evaluate(quotient.Left) / Evaluate(quotient.Right),
            _ => throw new InvalidOperationException("不支援的算式。")
        };
    }

    /// <summary>Dimension exponents of the result; literals are pure numbers, and both sides of + and - must agree.</summary>
    public FormulaDimension Dimension(IReadOnlyDictionary<string, FormulaDimension> inputs)
    {
        return Resolve(_root);

        FormulaDimension Resolve(Node node)
        {
            switch (node)
            {
                case Literal:
                    return FormulaDimension.None;
                case Input input:
                    return inputs[input.Name];
                case Operation operation:
                    var (left, right) = (Resolve(operation.Left), Resolve(operation.Right));
                    if (operation.Symbol is '*' or '/') return left.Combine(right, operation.Symbol == '*' ? 1 : -1);
                    return left.Equals(right) ? left : throw new InvalidOperationException($"「{operation.Symbol}」兩側的單位維度不同（{left}、{right}）。");
                default:
                    throw new InvalidOperationException("不支援的算式。");
            }
        }
    }

    private sealed class Parser(string text)
    {
        private int _position;
        private int _depth;

        public Node ParseAll()
        {
            var node = Sum();
            return Peek() == '\0' ? node : throw Error();
        }

        private Node Sum()
        {
            var node = Product();
            while (Peek() is '+' or '-') node = new Operation(text[_position++], node, Product());
            return node;
        }

        private Node Product()
        {
            var node = Primary();
            while (Peek() is '*' or '/') node = new Operation(text[_position++], node, Primary());
            return node;
        }

        private Node Primary()
        {
            var current = Peek();
            if (current == '(')
            {
                if (++_depth > MaxDepth) throw new InvalidOperationException($"括號最多 {MaxDepth} 層。");
                _position++;
                var node = Sum();
                if (Peek() != ')') throw Error();
                _position++;
                _depth--;
                return node;
            }
            var start = _position;
            if (char.IsAsciiLetter(current))
            {
                while (_position < text.Length && char.IsAsciiLetterOrDigit(text[_position])) _position++;
                return new Input(text[start.._position]);
            }
            while (_position < text.Length && (char.IsAsciiDigit(text[_position]) || text[_position] == '.')) _position++;
            return _position > start && decimal.TryParse(text[start.._position], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value)
                ? new Literal(value) : throw Error();
        }

        private char Peek()
        {
            while (_position < text.Length && text[_position] == ' ') _position++;
            return _position < text.Length ? text[_position] : '\0';
        }

        private InvalidOperationException Error() =>
            new($"算式第 {_position + 1} 個字元附近無法辨識；只可使用輸入代號、數字、+ - * / 與括號。");
    }
}

/// <summary>Exponents by unit dimension, for example mass 1 and energy -1.</summary>
public sealed class FormulaDimension(IReadOnlyDictionary<string, int> exponents) : IEquatable<FormulaDimension>
{
    public static readonly FormulaDimension None = new(new Dictionary<string, int>());
    private readonly SortedDictionary<string, int> _exponents =
        new(exponents.Where(item => item.Value != 0).ToDictionary(item => item.Key, item => item.Value), StringComparer.Ordinal);

    public static FormulaDimension Of(string dimension) => new(new Dictionary<string, int> { [dimension] = 1 });

    public FormulaDimension Combine(FormulaDimension other, int sign) => new(_exponents.Keys.Union(other._exponents.Keys)
        .ToDictionary(key => key, key => _exponents.GetValueOrDefault(key) + sign * other._exponents.GetValueOrDefault(key)));

    public bool Equals(FormulaDimension? other) => other is not null && _exponents.SequenceEqual(other._exponents);
    public override bool Equals(object? obj) => Equals(obj as FormulaDimension);
    public override int GetHashCode() => ToString().GetHashCode(StringComparison.Ordinal);
    public override string ToString() => _exponents.Count == 0 ? "無因次" : string.Join("·", _exponents.Select(item => item.Value == 1 ? item.Key : $"{item.Key}^{item.Value}"));
}
