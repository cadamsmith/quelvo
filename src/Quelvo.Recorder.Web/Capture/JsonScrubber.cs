// Compiled into Quelvo.Recorder.Web (net48) and, as linked source, into Quelvo.Replay.Tests (net10.0),
// so it must not use System.Web and must build for both.
using System.Text;

namespace Quelvo.Recorder.Web;

/// <summary>
/// Redacts values in a JSON document by the name of the property that holds them, rewriting the text in place:
/// everything it does not redact is copied as it was, whitespace and escapes included (ADR 0023). Array items take the
/// name of the property that holds the array. The reader keeps its own stack instead of recursing, so deep nesting
/// cannot overflow a request thread's stack; nesting deeper than <see cref="MaxDepth"/> is refused.
/// Throws <see cref="FormatException"/> for text that is not one valid JSON document.
/// </summary>
public static class JsonScrubber
{
    public const string RedactedValue = "\"" + PolicyScrubber.Redacted + "\"";

    public const int MaxDepth = 256;

    private enum State
    {
        Value,
        ValueOrEnd,
        KeyOrEnd,
        Key,
        Colon,
        CommaOrEnd,
        Done,
    }

    private sealed class Frame
    {
        public bool IsObject;
        public string? Name;
        public string Path = "$";
        public string? Key;
    }

    /// <summary>
    /// Rewrites <paramref name="json"/>. <paramref name="redact"/> decides from a property name (null for a value with
    /// no name) whether its value is redacted; kept values and property names go through <paramref name="patterns"/>.
    /// Redacted values are listed in <paramref name="redacted"/> as <c>json:$.path</c>.
    /// </summary>
    public static string Scrub(string json, Func<string?, bool> redact, Func<string, string> patterns, Action<string> redacted)
    {
        var output = new StringBuilder(json.Length);
        var stack = new List<Frame>();
        var state = State.Value;
        var i = 0;
        var n = json.Length;

        while (true)
        {
            var start = i;
            while (i < n && (json[i] == ' ' || json[i] == '\t' || json[i] == '\r' || json[i] == '\n'))
            {
                i++;
            }

            output.Append(json, start, i - start);
            if (i == n)
            {
                if (state != State.Done)
                {
                    throw new FormatException("JSON ends early.");
                }

                return output.ToString();
            }

            var c = json[i];
            switch (state)
            {
                case State.Value:
                case State.ValueOrEnd:
                    if (state == State.ValueOrEnd && c == ']')
                    {
                        i = Close(json, i, output, stack, ref state);
                        break;
                    }

                    if (c == '{' || c == '[')
                    {
                        if (stack.Count >= MaxDepth)
                        {
                            throw new FormatException($"JSON nested deeper than {MaxDepth}.");
                        }

                        var name = CurrentName(stack);
                        var path = CurrentPath(stack);
                        stack.Add(c == '{'
                            ? new Frame { IsObject = true, Name = name, Path = path }
                            : new Frame { IsObject = false, Name = name, Path = path + "[]" });
                        output.Append(c);
                        i++;
                        state = c == '{' ? State.KeyOrEnd : State.ValueOrEnd;
                        break;
                    }

                    var end = ScalarEnd(json, i);
                    Scalar(json.Substring(i, end - i), stack, output, redact, patterns, redacted);
                    i = end;
                    state = stack.Count == 0 ? State.Done : State.CommaOrEnd;
                    break;

                case State.KeyOrEnd:
                case State.Key:
                    if (state == State.KeyOrEnd && c == '}')
                    {
                        i = Close(json, i, output, stack, ref state);
                        break;
                    }

                    if (c != '"')
                    {
                        throw new FormatException("JSON property name expected.");
                    }

                    var keyEnd = StringEnd(json, i);
                    var rawKey = json.Substring(i, keyEnd - i);
                    stack[stack.Count - 1].Key = Decode(rawKey);
                    output.Append('"').Append(patterns(rawKey.Substring(1, rawKey.Length - 2))).Append('"');
                    i = keyEnd;
                    state = State.Colon;
                    break;

                case State.Colon:
                    if (c != ':')
                    {
                        throw new FormatException("JSON ':' expected.");
                    }

                    output.Append(c);
                    i++;
                    state = State.Value;
                    break;

                case State.CommaOrEnd:
                    var top = stack[stack.Count - 1];
                    if (c == ',')
                    {
                        output.Append(c);
                        i++;
                        state = top.IsObject ? State.Key : State.Value;
                    }
                    else if ((c == '}' && top.IsObject) || (c == ']' && !top.IsObject))
                    {
                        i = Close(json, i, output, stack, ref state);
                    }
                    else
                    {
                        throw new FormatException("JSON ',' or end of container expected.");
                    }

                    break;

                default:
                    throw new FormatException("Text after the end of the JSON document.");
            }
        }
    }

    private static int Close(string json, int i, StringBuilder output, List<Frame> stack, ref State state)
    {
        output.Append(json[i]);
        stack.RemoveAt(stack.Count - 1);
        state = stack.Count == 0 ? State.Done : State.CommaOrEnd;
        return i + 1;
    }

    private static void Scalar(
        string raw, List<Frame> stack, StringBuilder output, Func<string?, bool> redact, Func<string, string> patterns, Action<string> redacted)
    {
        if (raw == "null")
        {
            output.Append(raw);
            return;
        }

        if (redact(CurrentName(stack)))
        {
            output.Append(RedactedValue);
            redacted("json:" + CurrentPath(stack));
            return;
        }

        if (raw[0] == '"')
        {
            output.Append('"').Append(patterns(raw.Substring(1, raw.Length - 2))).Append('"');
            return;
        }

        // A number or boolean a pattern matches (a card number sent as a number) becomes a string.
        var scrubbed = patterns(raw);
        if (scrubbed == raw)
        {
            output.Append(raw);
        }
        else
        {
            output.Append('"').Append(scrubbed).Append('"');
        }
    }

    private static string? CurrentName(List<Frame> stack)
    {
        if (stack.Count == 0)
        {
            return null;
        }

        var top = stack[stack.Count - 1];
        return top.IsObject ? top.Key : top.Name;
    }

    private static string CurrentPath(List<Frame> stack)
    {
        if (stack.Count == 0)
        {
            return "$";
        }

        var top = stack[stack.Count - 1];
        return top.IsObject ? top.Path + "." + top.Key : top.Path;
    }

    private static int ScalarEnd(string json, int i)
    {
        var c = json[i];
        if (c == '"')
        {
            return StringEnd(json, i);
        }

        foreach (var literal in new[] { "true", "false", "null" })
        {
            if (string.CompareOrdinal(json, i, literal, 0, literal.Length) == 0)
            {
                return i + literal.Length;
            }
        }

        return NumberEnd(json, i);
    }

    /// <summary>The index just after the closing quote of the string that starts at <paramref name="i"/>.</summary>
    private static int StringEnd(string json, int i)
    {
        var j = i + 1;
        while (j < json.Length)
        {
            var c = json[j];
            if (c == '"')
            {
                return j + 1;
            }

            if (c == '\\')
            {
                j += 2;
                continue;
            }

            if (c < ' ')
            {
                throw new FormatException("Control character in a JSON string.");
            }

            j++;
        }

        throw new FormatException("Unterminated JSON string.");
    }

    private static int NumberEnd(string json, int i)
    {
        var j = i;
        if (j < json.Length && json[j] == '-')
        {
            j++;
        }

        if (j < json.Length && json[j] == '0')
        {
            j++;
        }
        else
        {
            j = Digits(json, j, required: true);
        }

        if (j < json.Length && json[j] == '.')
        {
            j = Digits(json, j + 1, required: true);
        }

        if (j < json.Length && (json[j] == 'e' || json[j] == 'E'))
        {
            j++;
            if (j < json.Length && (json[j] == '+' || json[j] == '-'))
            {
                j++;
            }

            j = Digits(json, j, required: true);
        }

        return j;
    }

    private static int Digits(string json, int j, bool required)
    {
        var start = j;
        while (j < json.Length && json[j] >= '0' && json[j] <= '9')
        {
            j++;
        }

        if (required && j == start)
        {
            throw new FormatException("JSON value expected.");
        }

        return j;
    }

    /// <summary>The text of a JSON string token, quotes included, with its escapes decoded.</summary>
    private static string Decode(string raw)
    {
        var text = new StringBuilder(raw.Length);
        for (var i = 1; i < raw.Length - 1; i++)
        {
            var c = raw[i];
            if (c != '\\')
            {
                text.Append(c);
                continue;
            }

            var e = raw[++i];
            switch (e)
            {
                case '"': text.Append('"'); break;
                case '\\': text.Append('\\'); break;
                case '/': text.Append('/'); break;
                case 'b': text.Append('\b'); break;
                case 'f': text.Append('\f'); break;
                case 'n': text.Append('\n'); break;
                case 'r': text.Append('\r'); break;
                case 't': text.Append('\t'); break;
                case 'u':
                    if (i + 4 > raw.Length - 2 || !ushort.TryParse(
                            raw.Substring(i + 1, 4), System.Globalization.NumberStyles.AllowHexSpecifier, System.Globalization.CultureInfo.InvariantCulture, out var code))
                    {
                        throw new FormatException("Bad \\u escape in a JSON string.");
                    }

                    text.Append((char)code);
                    i += 4;
                    break;
                default:
                    throw new FormatException("Bad escape in a JSON string.");
            }
        }

        return text.ToString();
    }
}
