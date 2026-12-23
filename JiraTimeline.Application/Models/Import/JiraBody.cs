using System.Text.Json;

namespace JiraTimeline.Application.Models;

/// <summary>Исходное значение REST v3 (ADF или строка) и его текстовое представление.</summary>
public record JiraBody(JsonElement Source, string Text);
