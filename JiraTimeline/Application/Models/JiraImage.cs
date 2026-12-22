namespace JiraTimeline.Application.Models;

/// <summary>Растровое изображение, полученное на стороне сервера.</summary>
public record JiraImage(byte[] Bytes, string MediaType);
