using System;
using System.Collections.Generic;
using System.Linq;

namespace DynamicsCrm.DevKit.Shared.Models
{
    // The wizard, CLI and deployment must agree on the exact message names.
    internal static class DataProviderMessages
    {
        private static readonly IReadOnlyList<string> Standard = Array.AsReadOnly(new[]
        {
            "Retrieve", "RetrieveMultiple", "Create", "Update", "Delete"
        });

        public static readonly IReadOnlyList<string> All = Array.AsReadOnly(Standard.Concat(new[]
        {
            "Upsert", "CreateMultiple", "UpdateMultiple", "DeleteMultiple", "UpsertMultiple"
        }).ToArray());

        public static IReadOnlyList<string> SelectEvents(bool allEvents) => allEvents ? All : Standard;
    }

    internal class DataProviderEvent
    {
        public Guid PluginTypeId { get; set; }

        public string Message { get; set; }

        public string DataSource { get; set; }
    }
}
