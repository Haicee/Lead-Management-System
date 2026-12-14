using System;

namespace LeadManagement.Desktop.Helpers
{
    /// <summary>
    /// Provides Eastern Time (America/New_York) timestamps regardless of the host PC's local timezone.
    /// </summary>
    public static class EasternTimeHelper
    {
        private static readonly TimeZoneInfo EasternZone = ResolveEasternTimeZone();

        private static TimeZoneInfo ResolveEasternTimeZone()
        {
            try
            {
                return TimeZoneInfo.FindSystemTimeZoneById("Eastern Standard Time");
            }
            catch
            {
                try
                {
                    return TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
                }
                catch
                {
                    return TimeZoneInfo.CreateCustomTimeZone(
                        "EST",
                        TimeSpan.FromHours(-5),
                        "Eastern Time",
                        "Eastern Standard Time");
                }
            }
        }

        public static DateTime Now => TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, EasternZone);

        public static DateTime Today => Now.Date;
    }
}
