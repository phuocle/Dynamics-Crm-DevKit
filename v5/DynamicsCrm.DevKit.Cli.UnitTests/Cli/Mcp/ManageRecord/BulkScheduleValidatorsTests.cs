#nullable enable
using DynamicsCrm.DevKit.Cli.Mcp.Tools.Data;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ManageRecord;

[TestClass]
public sealed class BulkScheduleValidatorsTests
{
    [TestMethod]
    public void TryValidateRecurrencePattern_CoversValidAndInvalidCases()
    {
        Assert.IsTrue(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern(
            "freq=daily;interval=2;count=5;", out var norm1, out var err1));
        Assert.AreEqual("FREQ=DAILY;INTERVAL=2;COUNT=5;", norm1);
        Assert.IsNull(err1);

        Assert.IsTrue(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern(
            "FREQ=WEEKLY", out var norm2, out _));
        Assert.AreEqual("FREQ=WEEKLY;", norm2);

        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("", out _, out var e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern(";;;", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("NOEQUALS", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("=VAL", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("FREQ=", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("BOGUS=1", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("FREQ=DAILY;FREQ=WEEKLY", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("FREQ=HOURLY", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("FREQ=DAILY;INTERVAL=0", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("FREQ=DAILY;INTERVAL=999", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("FREQ=DAILY;COUNT=0", out _, out e));
        Assert.IsNotNull(e);
        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryValidateRecurrencePattern("INTERVAL=1", out _, out e));
        Assert.IsNotNull(e);
    }

    [TestMethod]
    public void TryParseStartDateTimeUtc_CoversValidAndInvalidCases()
    {
        Assert.IsTrue(BulkScheduleAndTransactionOperations.TryParseStartDateTimeUtc(
            null, null, out var utcNowPlus5, out var tz1, out var err1));
        Assert.AreEqual("UTC", tz1);
        Assert.IsNull(err1);
        Assert.IsTrue(utcNowPlus5 > DateTime.UtcNow);

        Assert.IsTrue(BulkScheduleAndTransactionOperations.TryParseStartDateTimeUtc(
            "2026-05-01T02:00:00Z", "UTC", out var utcZ, out _, out _));
        Assert.AreEqual(new DateTime(2026, 5, 1, 2, 0, 0, DateTimeKind.Utc), utcZ);

        Assert.IsTrue(BulkScheduleAndTransactionOperations.TryParseStartDateTimeUtc(
            "2026-05-01T09:00:00+07:00", null, out var utcOffset, out _, out _));
        Assert.AreEqual(new DateTime(2026, 5, 1, 2, 0, 0, DateTimeKind.Utc), utcOffset);

        Assert.IsTrue(BulkScheduleAndTransactionOperations.TryParseStartDateTimeUtc(
            "2026-05-01T09:00:00", "SE Asia Standard Time", out var utcLocal, out var tz2, out _));
        Assert.AreEqual("SE Asia Standard Time", tz2);
        Assert.AreEqual(new DateTime(2026, 5, 1, 2, 0, 0, DateTimeKind.Utc), utcLocal);

        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryParseStartDateTimeUtc(
            "2026-05-01T02:00:00Z", "Not/A_Real_Zone", out _, out _, out var eZone));
        Assert.IsNotNull(eZone);

        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryParseStartDateTimeUtc(
            "not-a-dateZ", null, out _, out _, out var eBadZ));
        Assert.IsNotNull(eBadZ);

        Assert.IsFalse(BulkScheduleAndTransactionOperations.TryParseStartDateTimeUtc(
            "not-a-date", null, out _, out _, out var eBadLocal));
        Assert.IsNotNull(eBadLocal);
    }
}
