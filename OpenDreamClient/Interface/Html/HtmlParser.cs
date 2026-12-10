using OpenDreamShared.Dream;
using Robust.Shared.Utility;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace OpenDreamClient.Interface.Html;

// Super naive HTML parser for displaying formatted messages throughout the interface
public static class HtmlParser {
    private const string TagNotClosedError = "HTML tag was not closed";

    private static readonly ISawmill Sawmill;
    private static readonly HashSet<string> WarnedAttributes = new();

    /// <summary>
    /// The tag name, then each attribute as "name" or "name=value" (a quoted value keeps its quotes).
    /// As in HTML, a value can have no quotes (it stops at a space) and "=" can have spaces around it.
    /// TGMC writes style=font-size:16pt;text-align:center and &lt;font size = 2&gt;.
    /// </summary>
    private static string[] SplitTag(string tag) {
        var result = new List<string>();
        var i = 0;
        while (i < tag.Length) {
            while (i < tag.Length && char.IsWhiteSpace(tag[i]))
                i++;
            if (i >= tag.Length)
                break;

            var start = i;
            while (i < tag.Length && !char.IsWhiteSpace(tag[i]) && tag[i] != '=')
                i++;

            var name = tag[start..i];
            var j = i;
            while (j < tag.Length && char.IsWhiteSpace(tag[j]))
                j++;

            // The tag name takes no value
            if (result.Count == 0 || j >= tag.Length || tag[j] != '=') {
                result.Add(name);
                continue;
            }

            j++;
            while (j < tag.Length && char.IsWhiteSpace(tag[j]))
                j++;

            var valueStart = j;
            if (j < tag.Length && tag[j] is '"' or '\'') {
                var close = tag.IndexOf(tag[j], j + 1);
                j = close < 0 ? tag.Length : close + 1;
            } else {
                while (j < tag.Length && !char.IsWhiteSpace(tag[j]))
                    j++;
            }

            result.Add(name + "=" + tag[valueStart..j]);
            i = j;
        }

        return result.ToArray();
    }

    static HtmlParser() {
        Sawmill = IoCManager.Resolve<ILogManager>().GetSawmill("opendream.html_parser");
    }

    public static void Parse(string text, FormattedMessage appendTo) {
        StringBuilder currentText = new();
        Stack<string> tags = new();
        int i;

        void SkipWhitespace() {
            while (i < text.Length && char.IsWhiteSpace(text[i]))
                i++;
        }

        void PushCurrentText() {
            if (currentText.Length == 0)
                return;

            appendTo.AddText(currentText.ToString());
            currentText.Clear();
        }

        void SkipComment() {
            while ((i - 2 < 0 || (text[i - 2] != '-' || text[i - 1] != '-' || text[i] != '>')) && text.Length > 2)
                i++;
        }

        for (i = 0; i < text.Length; i++) {
            char c = text[i];

            switch (c) {
                case '<':
                    PushCurrentText();

                    i++;
                    SkipWhitespace();
                    if (i >= text.Length) {
                        Sawmill.Error(TagNotClosedError);
                        return;
                    }

                    bool closingTag = text[i] == '/';
                    if (closingTag)
                        i++;

                    // Gather everything between the '<' and '>'
                    do {
                        c = text[i];
                        if (c == '>')
                            break;

                        currentText.Append(c);
                        i++;
                    } while (i < text.Length);

                    if (c != '>') {
                        Sawmill.Error(TagNotClosedError);
                        return;
                    }

                    string insideTag = currentText.ToString();
                    string[] attributes = SplitTag(insideTag);
                    if (attributes.Length == 0) {
                        currentText.Clear();
                        break;
                    }

                    string tagType = attributes[0].ToLowerInvariant();

                    currentText.Clear();

                    if (tagType.StartsWith("!--") || tagType.StartsWith('!'))
                        break;

                    bool isSelfClosing = IsSelfClosing(tagType, attributes);

                    // remove self-closing slash if attached to tagType
                    tagType = tagType.TrimEnd('/');

                    // remove self-closing slash at end of attributes, if present
                    if (attributes.Length > 0) {
                        attributes[^1] = attributes[^1].TrimEnd('/');
                    }

                    if (closingTag) {
                        // As a browser: a close of a void element or of a tag not open does nothing; a close of an
                        // outer tag also closes the tags open in it. The text after it stays (LOG-4: the parse
                        // stopped there, and logged an error for each such chat message).
                        if (isSelfClosing)
                            break;

                        if (!tags.Contains(tagType)) {
                            WarnBadClose(tagType, tags.Count > 0 ? tags.Peek() : null);
                            break;
                        }

                        if (tags.Peek() != tagType)
                            WarnBadClose(tagType, tags.Peek());

                        while (tags.TryPop(out var open)) {
                            appendTo.Pop();
                            if (open == tagType)
                                break;
                        }
                    } else {
                        // If a comment contained other HTML tags, we need to make sure those also
                        // get skipped.
                        if (tagType == "!--") {
                            SkipComment();
                            continue;
                        }
                        if (!isSelfClosing) {
                            tags.Push(tagType);
                        }

                        if (tagType == "br") {
                            appendTo.PushNewline();
                        } else {
                            appendTo.PushTag(new MarkupNode(tagType, null, ParseAttributes(attributes)), selfClosing: isSelfClosing);
                        }
                    }

                    break;
                case '&':
                    // HTML named/numbered entity
                    int end = text.IndexOf(';', i);
                    if (end == -1) {
                        // browsers usually allow for some fallibility here
                        break;
                    }

                    string insideEntity = text.Substring(i + 1, end - (i + 1));
                    i = end;

                    if (insideEntity.StartsWith('#')) {
                        if (int.TryParse(insideEntity.Substring(1), out int result)) {
                            currentText.Append((char)result);
                        }
                    } else {
                        switch (insideEntity) {
                            case "nbsp": currentText.Append("\u00A0"); break;
                            case "lt": currentText.Append("<"); break;
                            case "gt": currentText.Append(">"); break;
                            case "amp": currentText.Append("&"); break;
                            case "quot": currentText.Append("\""); break;
                            case "apos": currentText.Append("'"); break;
                            case "cent": currentText.Append("¢"); break;
                            case "pound": currentText.Append("£"); break;
                            case "yen": currentText.Append("¥"); break;
                            case "euro": currentText.Append("€"); break;
                            case "copyright": currentText.Append("©"); break;
                            case "trademark": currentText.Append("®"); break;
                            default:
                                currentText.Append("&" + insideEntity + ";");
                                break;
                        }
                    }

                    break;
                case '\n':
                    PushCurrentText();
                    appendTo.PushNewline();
                    break;
                default:
                    // Not really HTML, but this is a very convenient place to put this
                    if (c == StringFormatting.Icon) {
                        // The appearance ID is encoded in the next 2 chars (4 bytes)
                        var upper = (ushort)text[++i];
                        var lower = (ushort)text[++i];
                        var appearanceId = (uint)((upper << 16) | lower);

                        PushCurrentText();
                        appendTo.PushTag(new MarkupNode("icon", new(appearanceId), null), true);
                        break;
                    }

                    currentText.Append(c);
                    break;
            }
        }

        PushCurrentText();
        while (tags.TryPop(out _))
            appendTo.Pop();
    }

    private static readonly HashSet<string> WarnedCloses = new();

    /// <summary>A bad closing tag is common in game markup: one debug line for each pair of tags</summary>
    private static void WarnBadClose(string tagType, string? open) {
        if (WarnedCloses.Add(tagType + ">" + open))
            Sawmill.Debug($"Closing tag </{tagType}> with <{open ?? "nothing"}> open (more of this pair not logged)");
    }

    /**
     * <summary>
     * Returns if a tag is written in old self-closing form, or if the tag
     * represents a void element, which must have no children
     * </summary>
     */
    private static bool IsSelfClosing(string tagType, string[] attributes) {
        if (tagType.EndsWith("/") || attributes[^1].EndsWith("/")) {
            return true;
        }

        switch (tagType) {
            case "area":
            case "base":
            case "br":
            case "col":
            case "embed":
            case "hr":
            case "img":
            case "input":
            case "link":
            case "meta":
            case "param":
            case "source":
            case "track":
            case "wbr":
                return true;

            default:
                return false;
        }
    }

    private static Dictionary<string, MarkupParameter> ParseAttributes(string[] attributes) {
        Dictionary<string, MarkupParameter> parsedAttributes = new();

        for (int i = 1; i < attributes.Length; i++) { // First one should be the tag type, skip it
            string attribute = attributes[i];

            if (attribute == "") // tag ended with a detached self-closing slash
                continue;

            int equalsIndex = attribute.IndexOf('=');
            if (equalsIndex == -1)
                continue;

            string attributeName = attribute.Substring(0, equalsIndex).ToLowerInvariant();
            string attributeValue = attribute.Substring(equalsIndex + 1);
            if (attributeValue.Length == 0)
                continue;

            // A value with no quotes is used as it is
            string attributeTextValue = attributeValue;
            if (attributeValue[0] is '"' or '\'') {
                attributeTextValue = attributeValue.Length > 1 && attributeValue[^1] == attributeValue[0]
                    ? attributeValue.Substring(1, attributeValue.Length - 2)
                    : attributeValue.Substring(1);
            }

            MarkupParameter parameter;
            switch (attributeName) {
                case "size":
                    long.TryParse(attributeTextValue, out var longValue);
                    parameter = new(longValue);
                    break;
                case "color":
                    if (!Color.TryFromName(attributeTextValue, out var color))
                        color = Color.TryFromHex(attributeTextValue, out var parsedColor) ? parsedColor : Color.Black;

                    parameter = new(color);
                    break;
                case "align":
                case "valign":
                case "face":
                case "style":
                // Maptext leans on the map control's stylesheet far more than on inline
                // styles: SS13's MAPTEXT() macro emits nothing but <span class='maptext'>,
                // so dropping this attribute threw away the font, colour and alignment of
                // every runechat message.
                case "class":
                // An icon in maptext: <IMG CLASS=icon SRC=[ref] ICONSTATE='state'>
                case "src":
                case "iconstate":
                case "icondir":
                case "iconframe":
                    parameter = new(attributeTextValue);
                    break;
                default:
                    if (WarnedAttributes.Add(attributeName))
                        Sawmill.Debug($"Unimplemented HTML attribute \"{attributeName}\"");
                    continue;
            }

            parsedAttributes.TryAdd(attributeName, parameter); // The first one counts, as in HTML
        }

        return parsedAttributes;
    }
}
