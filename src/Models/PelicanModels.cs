using System.Text.Json.Serialization;

namespace zAutoRestart7MC.Models;

public sealed class PelicanServerListResponse
{
  [JsonPropertyName("object")]
  public string Object { get; set; } = string.Empty;

  [JsonPropertyName("data")]
  public List<PelicanServerItem> Data { get; set; } = [];

  [JsonPropertyName("meta")]
  public PelicanMeta? Meta { get; set; }
}

public sealed class PelicanServerItem
{
  [JsonPropertyName("object")]
  public string Object { get; set; } = string.Empty;

  [JsonPropertyName("attributes")]
  public PelicanServerAttributes? Attributes { get; set; }
}

public sealed class PelicanServerAttributes
{
  [JsonPropertyName("id")]
  public int Id { get; set; }

  [JsonPropertyName("uuid")]
  public string Uuid { get; set; } = string.Empty;

  [JsonPropertyName("identifier")]
  public string Identifier { get; set; } = string.Empty;

  [JsonPropertyName("name")]
  public string Name { get; set; } = string.Empty;

  [JsonPropertyName("suspended")]
  public bool Suspended { get; set; }
}

public sealed class PelicanMeta
{
  [JsonPropertyName("pagination")]
  public PelicanPagination? Pagination { get; set; }
}

public sealed class PelicanPagination
{
  [JsonPropertyName("total")]
  public int Total { get; set; }

  [JsonPropertyName("count")]
  public int Count { get; set; }

  [JsonPropertyName("per_page")]
  public int PerPage { get; set; }

  [JsonPropertyName("current_page")]
  public int CurrentPage { get; set; }

  [JsonPropertyName("total_pages")]
  public int TotalPages { get; set; }
}

public sealed class PelicanPowerRequest
{
  [JsonPropertyName("signal")]
  public string Signal { get; set; } = string.Empty;
}
