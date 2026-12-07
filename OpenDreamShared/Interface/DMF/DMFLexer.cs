using System;
using System.Text;

namespace OpenDreamShared.Interface.DMF;

/// <param name="urlDecode">Unquoted values are URL-decoded, as winset() does</param>
public sealed class DMFLexer(string source, bool urlDecode = false) {
    public enum TokenType {
        Error,

        EndOfFile,
        Newline,
        Period,
        Semicolon,
        Equals,
        Value,
        Elem,
        Macro,
        Menu,
        Window,
        Attribute,
        Ternary,
        Colon,
        Lookup,
    }

    public struct Token(TokenType type, string text) {
        public TokenType Type = type;
        public string Text = text;

        public Token(TokenType type, char textChar) : this(type, textChar.ToString()) { }
    }

    private int _currentSourceIndex;

    /// <summary>
    /// Whether we're parsing an attribute name or attribute value
    /// </summary>
    private bool _parsingAttributeName = true;

    /// <summary>Whether the last token was "=", so a value comes next</summary>
    private bool _afterEquals;

    private bool AtEndOfSource => _currentSourceIndex >= source.Length;

    /// <summary>A "?" came and its ":" did not yet</summary>
    private bool _ternaryOpen;

    /// <summary>The last token was a value</summary>
    private bool _afterValue;

    public Token NextToken() {
        bool afterValue = _afterValue;
        var token = ReadToken(afterValue);
        _afterValue = token.Type == TokenType.Value;
        if (token.Type == TokenType.Ternary)
            _ternaryOpen = true;
        else if (token.Type == TokenType.Colon)
            _ternaryOpen = false;
        return token;
    }

    private Token ReadToken(bool afterValue) {
        char c = GetCurrent();
        bool afterEquals = _afterEquals;
        _afterEquals = false;

        while (c is ' ' or '\r' or '\t') // Skip these
            c = Advance();

        switch (c) {
            case '\0':
                return new(TokenType.EndOfFile, c);
            case '\n':
                Advance();
                _parsingAttributeName = true;
                return new(TokenType.Newline, c);
            case '.' when !afterEquals: // A value can start with it, such as ".output x"
                Advance();
                _parsingAttributeName = true; // Still parsing an attribute name, the last one was actually an element name!
                return new(TokenType.Period, c);
            case ';':
            case '&' when urlDecode: // list2params() text, as winset() with a list
                Advance();
                _parsingAttributeName = true;
                return new(TokenType.Semicolon, c);
            case '=':
                Advance();
                _afterEquals = true;
                _parsingAttributeName = false;
                return new(TokenType.Equals, c);
            case '\'': // TODO: Single-quoted values probably refer to resources and shouldn't be treated as strings
            case '"': {
                StringBuilder textBuilder = new StringBuilder(c.ToString());

                while (Advance() != c && !AtEndOfSource) {
                    if (GetCurrent() == '\\') {
                        Advance();

                        switch (GetCurrent()) {
                            case '"':
                            case '\\': textBuilder.Append(GetCurrent()); break;
                            case 't': textBuilder.Append('\t'); break;
                            case 'n': textBuilder.Append('\n'); break;
                            default: throw new Exception($"Invalid escape sequence '\\{GetCurrent()}'");
                        }
                    } else {
                        textBuilder.Append(GetCurrent());
                    }
                }

                if (GetCurrent() != c) throw new Exception($"Expected '{c}' got '{GetCurrent()}'");
                textBuilder.Append(c);
                Advance();

                string text = textBuilder.ToString();

                // Strings are treated the same un-quoted values except they can use escape codes
                return new(TokenType.Value, text.Substring(1, text.Length - 2));
            }
            case '?':{
                Advance();
                return new(TokenType.Ternary, c);
            }
            // If _parsingAttributeName is true, we're parsing ":[type].whatever". But a ":" just after the value of a
            // ternary's statement is its else: "input.focus=true?map.focus=true:input.focus=true" (TGMC's Tab macro).
            case ':' when _parsingAttributeName == false || (_ternaryOpen && afterValue): {
                _parsingAttributeName = true;
                Advance();
                return new(TokenType.Colon, c);
            }
            case '[': {
                Advance();
                if(GetCurrent() != '[') //must be [[
                    throw new Exception("Expected '['");

                StringBuilder textBuilder = new StringBuilder("[[");

                while (Advance() != ']' && !AtEndOfSource) {
                    textBuilder.Append(GetCurrent());
                }

                if (GetCurrent() != ']') throw new Exception("Expected ']'");
                Advance();
                textBuilder.Append("]]");
                return new(TokenType.Lookup, textBuilder.ToString());
            }
            default: {
                if (!char.IsAscii(c)) {
                    Advance();
                    return new(TokenType.Error, $"Invalid character: {char.ToString(c)}");
                }

                var textBuilder = new StringBuilder();
                textBuilder.Append(c);

                while (!char.IsWhiteSpace(Advance()) && GetCurrent() is not ';' and not '=' and not '?' and not ':' && !(urlDecode && GetCurrent() == '&') && !(_parsingAttributeName && GetCurrent() == '.') && !AtEndOfSource)
                    textBuilder.Append(GetCurrent());

                var text = textBuilder.ToString();

                TokenType tokenType;
                if (_parsingAttributeName) {
                    tokenType = text switch {
                        "elem" => TokenType.Elem,
                        "macro" => TokenType.Macro,
                        "menu" => TokenType.Menu,
                        "window" => TokenType.Window,
                        _ => TokenType.Attribute
                    };

                    _parsingAttributeName = false;
                } else {
                    tokenType = TokenType.Value;
                    _parsingAttributeName = true;
                    if (urlDecode)
                        text = UrlDecode(text);
                }

                return new(tokenType, text);
            }
        }
    }

    /// <summary>"+" becomes a space and "%xx" becomes its byte. Bytes are UTF-8.</summary>
    private static string UrlDecode(string text) {
        if (text.IndexOfAny(['%', '+']) == -1)
            return text;

        var bytes = new System.Collections.Generic.List<byte>(text.Length);
        for (int i = 0; i < text.Length; i++) {
            char c = text[i];
            if (c == '+') {
                bytes.Add((byte)' ');
            } else if (c == '%' && i + 2 < text.Length && HexValue(text[i + 1]) >= 0 && HexValue(text[i + 2]) >= 0) {
                bytes.Add((byte)(HexValue(text[i + 1]) * 16 + HexValue(text[i + 2])));
                i += 2;
            } else {
                bytes.AddRange(Encoding.UTF8.GetBytes(c.ToString()));
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static int HexValue(char c) => c switch {
        >= '0' and <= '9' => c - '0',
        >= 'a' and <= 'f' => c - 'a' + 10,
        >= 'A' and <= 'F' => c - 'A' + 10,
        _ => -1
    };

    private char GetCurrent() {
        return !AtEndOfSource ? source[_currentSourceIndex] : '\0';
    }

    private char Advance() {
        _currentSourceIndex++;
        return GetCurrent();
    }
}
