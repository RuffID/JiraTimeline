namespace JiraTimeline.Application.Models;

/// <summary>Постоянный ключ изображения, независимый от переименования проекта.</summary>
public readonly record struct IconKey(string Site, IconKind Kind, string Id);
