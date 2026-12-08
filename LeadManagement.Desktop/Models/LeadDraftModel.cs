using System;
using System.Text.Json.Serialization;

namespace LeadManagement.Desktop.Models
{
    /// <summary>
    /// Represents a saved filtered lead list draft from `lead_drafts`.
    /// </summary>
    public class LeadDraftModel
    {
        [JsonPropertyName("id")]
        public int Id { get; set; }

        [JsonPropertyName("draft_name")]
        public string DraftName { get; set; } = string.Empty;

        [JsonPropertyName("total_leads")]
        public int TotalLeads { get; set; }

        [JsonPropertyName("filter_summary")]
        public string? FilterSummary { get; set; }

        [JsonPropertyName("created_at")]
        public string CreatedAt { get; set; } = string.Empty;

        [JsonIgnore]
        public string FormattedLeadCount => $"{TotalLeads:N0} lead{(TotalLeads == 1 ? "" : "s")}";

        [JsonIgnore]
        public string FormattedDate
        {
            get
            {
                if (DateTime.TryParse(CreatedAt, out var dt))
                    return dt.ToString("MMM dd, yyyy HH:mm");
                return CreatedAt;
            }
        }
    }
}
