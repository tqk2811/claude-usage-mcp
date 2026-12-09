namespace ClaudeUsageTray.Usage.Models;

/// <summary>API list price of one model, USD per 1M tokens.</summary>
public sealed record ModelPrice(double Input, double Output, double CacheRead, double CacheWrite5m, double CacheWrite1h);
