using System;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text;
using UELib.Core;

namespace UELib.UnrealScript
{
    public static class PropertyDisplay
    {
        /// <summary>
        /// Recodes escaped characters
        /// https://stackoverflow.com/a/14087738/617087
        /// </summary>
        public static string FormatLiteral(string input)
        {
            var literal = new StringBuilder(input.Length + 2);
            literal.Append("\"");
            foreach (char c in input)
            {
                switch (c)
                {
                    case '\"':
                        literal.Append("\\\"");
                        break;
                    case '\\':
                        literal.Append(@"\\");
                        break;
                    case '\n':
                        literal.Append(@"\n");
                        break;
                    case '\r':
                        literal.Append(@"\r");
                        break;
                    default:
                        literal.Append(c);
                        break;
                }
            }

            literal.Append("\"");
            return literal.ToString();
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(UName input)
        {
            return $"'{input}'";
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(byte input)
        {
            return input.ToString(CultureInfo.InvariantCulture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(bool input)
        {
            return input ? "true" : "false";
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(short input)
        {
            return input.ToString("D", CultureInfo.InvariantCulture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(ushort input)
        {
            return input.ToString("D", CultureInfo.InvariantCulture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(int input)
        {
            return input.ToString("D", CultureInfo.InvariantCulture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(uint input)
        {
            return input.ToString("D", CultureInfo.InvariantCulture);
        }

        /// <summary>
        /// Returns the shortest representation that compiles to exactly the same float.
        /// </summary>
        public static string FormatLiteral(float input)
        {
            if (float.IsNaN(input) || float.IsInfinity(input))
            {
                return input.ToString(CultureInfo.InvariantCulture);
            }

            if (input == 0)
            {
                return float.IsNegativeInfinity(1 / input) ? "-0.0" : "0.0";
            }

            string number = input.ToString("R", CultureInfo.InvariantCulture);
            int exponentIndex = number.IndexOf('E');
            if (exponentIndex != -1)
            {
                number = ExpandExponent(
                    number.Substring(0, exponentIndex),
                    int.Parse(number.Substring(exponentIndex + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture)
                );
            }

            return number.IndexOf('.') == -1 ? number + ".0" : number;
        }

        // The script compiler does not support scientific notation, e.g. 1E-05
        private static string ExpandExponent(string number, int exponent)
        {
            string sign = number[0] == '-' ? "-" : string.Empty;
            number = number.Substring(sign.Length);

            int point = number.IndexOf('.');
            string digits = number.Replace(".", string.Empty);
            int position = (point == -1 ? number.Length : point) + exponent;
            if (position <= 0)
            {
                return $"{sign}0.{new string('0', -position)}{digits}";
            }

            return position >= digits.Length
                ? sign + digits.PadRight(position, '0')
                : $"{sign}{digits.Substring(0, position)}.{digits.Substring(position)}";
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(double input)
        {
            return input.ToString("F15", CultureInfo.InvariantCulture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(long input)
        {
            return input.ToString("D", CultureInfo.InvariantCulture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(ulong input)
        {
            return input.ToString("D", CultureInfo.InvariantCulture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatLiteral(UObject? input)
        {
            return input != null
                ? input.GetReferencePath()
                : "none";
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatExport(float input)
        {
            return input.ToString("+000000.000000;-000000.000000", CultureInfo.InvariantCulture);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatExport(ref UVector input)
        {
            return $"{FormatExport(input.X)}," +
                   $"{FormatExport(input.Y)}," +
                   $"{FormatExport(input.Z)}";
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatOffset(short input)
        {
            return $"{input:X3}h";
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatOffset(int input)
        {
            return $"{input:X4}h";
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static string FormatT3DElementAccess(string index, uint version)
        {
            // FIXME: version
            return version >= 100
                ? $"[{index}]"
                : $"({index})";
        }
    }
}
