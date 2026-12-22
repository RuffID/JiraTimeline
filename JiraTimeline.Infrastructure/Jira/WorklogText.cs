using System.Text;
using System.Text.Json;

namespace JiraTimeline.Infrastructure.Jira;

/// <summary>Преобразует обычный текст и Atlassian Document Format в безопасный текст без HTML.</summary>
public static class WorklogText
{
    /// <summary>Читает текст списания из comment или сообщение в обсуждении из body.</summary>
    public static string? Read(JsonElement log, string property = "comment")
    {
        if (!log.TryGetProperty(property, out JsonElement comment))
        {
            return null;
        }

        if (comment.ValueKind == JsonValueKind.String)
        {
            return comment.GetString();
        }

        StringBuilder text = new();
        Append(comment, text);
        return text.ToString().TrimEnd();
    }

    /// <summary>Сохраняет абзацы, переносы, упоминания, ссылки и содержимое вложенных блоков.</summary>
    private static void Append(JsonElement node, StringBuilder text)
    {
        if (node.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        string? kind = Value(node, "type");
        if (kind == "hardBreak")
        {
            text.AppendLine();
            return;
        }

        if (kind == "listItem")
        {
            text.Append("• ");
        }

        string? label = Value(node, "text");
        string? link = Link(node);
        if (link is not null && label != link && !string.IsNullOrEmpty(label))
        {
            text.Append('[').Append(label).Append('|').Append(link).Append(']');
        }
        else
        {
            text.Append(label ?? link);
        }

        if (node.TryGetProperty("attrs", out JsonElement attrs))
        {
            string? alt = Value(attrs, "alt");
            if (kind is "media" or "mediaInline" && !string.IsNullOrWhiteSpace(alt))
            {
                text.Append('!').Append(alt).Append('!');
            }
            else
            {
                text.Append(Value(attrs, "text") ?? Value(attrs, "shortName") ?? Value(attrs, "url") ?? alt);
            }
        }

        if (node.TryGetProperty("content", out JsonElement content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement child in content.EnumerateArray())
            {
                Append(child, text);
            }
        }

        if (kind is "paragraph" or "heading" or "codeBlock" or "tableRow")
        {
            text.AppendLine();
        }
    }

    /// <summary>Сохраняет адрес подписанной ссылки в текстовом формате Jira.</summary>
    private static string? Link(JsonElement node)
    {
        if (!node.TryGetProperty("marks", out JsonElement marks) || marks.ValueKind != JsonValueKind.Array)
        {
            return null;
        }

        foreach (JsonElement mark in marks.EnumerateArray())
        {
            if (Value(mark, "type") == "link" && mark.TryGetProperty("attrs", out JsonElement attrs))
            {
                string? href = Value(attrs, "href");
                if (Uri.TryCreate(href, UriKind.Absolute, out Uri? address) && address.Scheme is "http" or "https")
                {
                    return href;
                }
            }
        }

        return null;
    }

    /// <summary>Извлекает строковое поле узла.</summary>
    private static string? Value(JsonElement node, string key)
    {
        if (node.ValueKind == JsonValueKind.Object && node.TryGetProperty(key, out JsonElement value)
            && value.ValueKind == JsonValueKind.String)
        {
            return value.GetString();
        }

        return null;
    }
}
