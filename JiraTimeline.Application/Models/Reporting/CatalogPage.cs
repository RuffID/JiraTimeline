namespace JiraTimeline.Application.Models;

/// <summary>Страница одного из больших справочников с числом совпадений.</summary>
public record CatalogPage(int Count, List<CatalogItem> Items);
