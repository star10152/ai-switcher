using System.Globalization;
using System.Text;

namespace AISwitcher;

internal static class SpotlightCalculator
{
    public static bool TryEvaluate(string input, out string result)
    {
        result = "";
        // 每个递归节点至少消耗一个字符，限制输入也限制了最大递归深度。
        if (input.Length is 0 or > 256) return false;
        try
        {
            string expression = input.Normalize(NormalizationForm.FormKC)
                .Replace('×', '*').Replace('÷', '/').Replace('−', '-');
            if (!expression.Any(ch => ch is '+' or '-' or '*' or '/' or '%' or '^' or '(')) return false;
            var parser = new Parser(expression);
            double value = parser.Sum();
            if (!parser.AtEnd || !parser.HasOperation) return false;
            result = (value == 0 ? 0d : value).ToString("G15", CultureInfo.InvariantCulture);
            return true;
        }
        catch (Exception ex) when (ex is FormatException or ArgumentException) { return false; }
    }

    private sealed class Parser(string source)
    {
        private int _position;
        public bool HasOperation { get; private set; }
        public bool AtEnd => Peek() == '\0' && _position == source.Length;

        public double Sum()
        {
            double value = Product();
            while (Peek() is '+' or '-')
            {
                char op = source[_position++];
                double other = Product();
                value = Finite(op == '+' ? value + other : value - other);
                HasOperation = true;
            }
            return value;
        }

        private double Product()
        {
            double value = Unary();
            while (Peek() is '*' or '/' or '%')
            {
                char op = source[_position++];
                double other = Unary();
                value = Finite(op switch { '*' => value * other, '/' => value / other, _ => value % other });
                HasOperation = true;
            }
            return value;
        }

        private double Unary() => Take('+') ? Unary() : Take('-') ? -Unary() : Power();

        private double Power()
        {
            double value = Primary();
            if (!Take('^')) return value;
            HasOperation = true;
            return Finite(Math.Pow(value, Unary()));
        }

        private double Primary()
        {
            if (Take('('))
            {
                double value = Sum();
                Require(')');
                return value;
            }

            int start = _position;
            if (char.IsAsciiLetter(Peek()))
            {
                while (_position < source.Length && char.IsAsciiLetter(source[_position])) _position++;
                string name = source[start.._position].ToLowerInvariant();
                if (name == "pi") return Math.PI;
                if (name == "e") return Math.E;
                Require('(');
                double argument = Sum();
                Require(')');
                HasOperation = true;
                return Finite(name switch
                {
                    "sqrt" => Math.Sqrt(argument), "abs" => Math.Abs(argument),
                    "round" => Math.Round(argument, MidpointRounding.AwayFromZero),
                    "floor" => Math.Floor(argument), "ceil" => Math.Ceiling(argument),
                    "sin" => Math.Sin(argument), "cos" => Math.Cos(argument), "tan" => Math.Tan(argument),
                    "log" => Math.Log10(argument), "ln" => Math.Log(argument),
                    _ => throw new FormatException()
                });
            }

            while (_position < source.Length && (char.IsAsciiDigit(source[_position]) || source[_position] == '.')) _position++;
            if (!double.TryParse(source.AsSpan(start, _position - start), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out double number)) throw new FormatException();
            return Finite(number);
        }

        private char Peek()
        {
            while (_position < source.Length && char.IsWhiteSpace(source[_position])) _position++;
            return _position < source.Length ? source[_position] : '\0';
        }

        private bool Take(char token)
        {
            if (Peek() != token) return false;
            _position++;
            return true;
        }

        private void Require(char token)
        {
            if (!Take(token)) throw new FormatException();
        }

        private static double Finite(double value) => double.IsFinite(value) ? value : throw new FormatException();
    }
}
