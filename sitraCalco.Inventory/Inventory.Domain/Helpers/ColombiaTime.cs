namespace Inventory.Domain.Helpers
{
    public static class ColombiaTime
    {
        private static readonly TimeZoneInfo TimeZone = TimeZoneInfo.FindSystemTimeZoneById("America/Bogota");

        public static DateTime Now(TimeProvider? timeProvider = null)
        {
            var provider = timeProvider ?? TimeProvider.System;

            return TimeZoneInfo.ConvertTime(provider.GetUtcNow(), TimeZone).DateTime;
        }

        public static DateTime Today(TimeProvider? timeProvider = null)
        {
            return Now(timeProvider).Date;
        }
    }
}