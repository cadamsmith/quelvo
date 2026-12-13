#nullable disable

using System;

namespace Harbour.Tokens
{
    /// <summary>
    /// Was System.Web's HttpServerUtility.UrlTokenEncode/UrlTokenDecode (ADR 0209), in the same format, so tokens
    /// stored before the migration still match: base64 with '-' for '+', '_' for '/', and the count of dropped '='
    /// padding characters as a last digit. ASP.NET Core's WebEncoders.Base64UrlEncode leaves that digit off.
    /// </summary>
    internal static class UrlToken
    {
        public static string Encode(byte[] input)
        {
            if (input == null)
            {
                throw new ArgumentNullException(nameof(input));
            }

            if (input.Length < 1)
            {
                return string.Empty;
            }

            var base64 = Convert.ToBase64String(input);
            var end = base64.Length;
            while (end > 0 && base64[end - 1] == '=')
            {
                end--;
            }

            var token = new char[end + 1];
            for (var i = 0; i < end; i++)
            {
                token[i] = base64[i] switch { '+' => '-', '/' => '_', var c => c };
            }

            token[end] = (char)('0' + (base64.Length - end));
            return new string(token);
        }

        public static byte[] Decode(string input)
        {
            if (input == null)
            {
                throw new ArgumentNullException(nameof(input));
            }

            var length = input.Length;
            if (length < 1)
            {
                return Array.Empty<byte>();
            }

            var padding = input[length - 1] - '0';
            if (padding < 0 || padding > 10)
            {
                return null;
            }

            var base64 = new char[length - 1 + padding];
            for (var i = 0; i < length - 1; i++)
            {
                base64[i] = input[i] switch { '-' => '+', '_' => '/', var c => c };
            }

            for (var i = length - 1; i < base64.Length; i++)
            {
                base64[i] = '=';
            }

            return Convert.FromBase64CharArray(base64, 0, base64.Length);
        }
    }
}
