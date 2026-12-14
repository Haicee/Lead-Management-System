using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LeadManagement.Desktop.Models
{
    public class SyncEventsResponse
    {
        [JsonPropertyName("latest_id")]
        public long LatestId { get; set; }

        [JsonPropertyName("events")]
        public List<SyncEventModel> Events { get; set; } = new();
    }

    public class SyncEventModel
    {
        [JsonPropertyName("id")]
        public long Id { get; set; }

        [JsonPropertyName("actor_id")]
        public int? ActorId { get; set; }

        [JsonPropertyName("actor_name")]
        public string ActorName { get; set; } = string.Empty;

        [JsonPropertyName("actor_role")]
        public string ActorRole { get; set; } = string.Empty;

        [JsonPropertyName("event_type")]
        public string EventType { get; set; } = string.Empty;

        [JsonPropertyName("scope")]
        public string Scope { get; set; } = string.Empty;

        [JsonPropertyName("target_client_id")]
        public int? TargetClientId { get; set; }

        [JsonPropertyName("title")]
        public string Title { get; set; } = string.Empty;

        [JsonPropertyName("message")]
        public string Message { get; set; } = string.Empty;

        [JsonPropertyName("created_at")]
        public string CreatedAt { get; set; } = string.Empty;
    }
}
