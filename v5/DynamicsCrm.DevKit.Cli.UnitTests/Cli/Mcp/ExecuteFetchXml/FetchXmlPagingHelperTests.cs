using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Reflection;
using System.Xml.Linq;

using DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper;
using DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.Shared;

namespace DynamicsCrm.DevKit.Cli.UnitTests.Cli.Mcp.ExecuteFetchXml;

/// <summary>
/// Tests for FetchXmlPagingHelper.ApplyPaging() — a pure static XML manipulation method.
/// The class is internal, so we access it via reflection.
/// </summary>
[TestClass]
public class FetchXmlPagingHelperTests
{
    private static readonly Type HelperType = typeof(DynamicsCrm.DevKit.Cli.Mcp.McpServerHost).Assembly
        .GetType("DynamicsCrm.DevKit.Cli.Mcp.Tools.Helper.FetchXmlPagingHelper")!;

    private static readonly MethodInfo ApplyPagingMethod = HelperType
        .GetMethod("ApplyPaging", BindingFlags.Public | BindingFlags.Static)!;

    private const string BasicFetchXml =
        "<fetch><entity name='account'><attribute name='name'/></entity></fetch>";

    /// <summary>
    /// Helper to invoke the internal static ApplyPaging method via reflection.
    /// </summary>
    private static string ApplyPaging(string fetchXml, int page, int count, string? pagingCookie = null)
    {
        return (string)ApplyPagingMethod.Invoke(null, new object?[] { fetchXml, page, count, pagingCookie })!;
    }

    [TestMethod]
    public void ApplyPaging_SetsPageAndCount()
    {
        var result = ApplyPaging(BasicFetchXml, 1, 100);

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        Assert.AreEqual("1", fetch.Attribute("page")?.Value);
        Assert.AreEqual("100", fetch.Attribute("count")?.Value);
    }

    [TestMethod]
    public void ApplyPaging_PageTwo_SetsCorrectPage()
    {
        var result = ApplyPaging(BasicFetchXml, 2, 50);

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        Assert.AreEqual("2", fetch.Attribute("page")?.Value);
        Assert.AreEqual("50", fetch.Attribute("count")?.Value);
    }

    [TestMethod]
    public void ApplyPaging_StripsTopAttribute()
    {
        var fetchWithTop =
            "<fetch top='10'><entity name='account'><attribute name='name'/></entity></fetch>";

        var result = ApplyPaging(fetchWithTop, 1, 100);

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        Assert.IsNull(fetch.Attribute("top"), "top attribute should be stripped");
        Assert.AreEqual("1", fetch.Attribute("page")?.Value);
        Assert.AreEqual("100", fetch.Attribute("count")?.Value);
    }

    [TestMethod]
    public void ApplyPaging_WithPagingCookie_PreservesCookieExactly()
    {
        var cookie = "<cookie page=\"1\"><accountid last=\"{11111111-1111-1111-1111-111111111111}\" /></cookie>";

        var result = ApplyPaging(BasicFetchXml, 2, 100, cookie);

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        var pagingCookieAttr = fetch.Attribute("paging-cookie");
        Assert.IsNotNull(pagingCookieAttr, "paging-cookie attribute should be set");
        // XDocument.SetAttributeValue stores the raw string; XDocument.Parse decodes XML escaping.
        // So the .Value property returns the original cookie string.
        Assert.AreEqual(cookie, pagingCookieAttr.Value,
            "Cookie must be preserved exactly — XDocument handles XML encoding internally");
    }

    [TestMethod]
    public void ApplyPaging_WithPagingCookie_NotDoubleEncoded()
    {
        var cookie = "<cookie page=\"1\"><accountid last=\"{22222222-2222-2222-2222-222222222222}\" /></cookie>";

        var result = ApplyPaging(BasicFetchXml, 2, 100, cookie);

        // The serialized XML string must NOT contain double-encoded sequences like &amp;lt;
        Assert.IsFalse(result.Contains("&amp;lt;"),
            "Paging cookie must not be double-encoded — &amp;lt; found in output");
        Assert.IsFalse(result.Contains("&amp;quot;"),
            "Paging cookie must not be double-encoded — &amp;quot; found in output");
    }

    [TestMethod]
    public void ApplyPaging_WithNullCookie_RemovesPagingCookie()
    {
        var result = ApplyPaging(BasicFetchXml, 1, 100, null);

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        Assert.IsNull(fetch.Attribute("paging-cookie"), "paging-cookie should be removed when null");
    }

    [TestMethod]
    public void ApplyPaging_WithEmptyCookie_RemovesPagingCookie()
    {
        var result = ApplyPaging(BasicFetchXml, 1, 100, "");

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        Assert.IsNull(fetch.Attribute("paging-cookie"), "paging-cookie should be removed when empty");
    }

    [TestMethod]
    public void ApplyPaging_WithWhitespaceOnlyCookie_RemovesPagingCookie()
    {
        var result = ApplyPaging(BasicFetchXml, 1, 100, "   ");

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        Assert.IsNull(fetch.Attribute("paging-cookie"), "paging-cookie should be removed when whitespace-only");
    }

    [TestMethod]
    public void ApplyPaging_InvalidXml_ThrowsException()
    {
        try
        {
            ApplyPaging("not valid xml", 1, 100);
            Assert.Fail("Expected TargetInvocationException to be thrown");
        }
        catch (TargetInvocationException ex)
        {
            // Inner exception should be XmlException
            Assert.IsNotNull(ex.InnerException, "Should have an inner exception");
        }
    }

    [TestMethod]
    public void ApplyPaging_PreservesEntityContent()
    {
        var fetchWithFilter =
            "<fetch><entity name='account'><attribute name='name'/><filter><condition attribute='statecode' operator='eq' value='0'/></filter></entity></fetch>";

        var result = ApplyPaging(fetchWithFilter, 1, 50);

        Assert.IsTrue(result.Contains("statecode"), "Filter content should be preserved");
        Assert.IsTrue(result.Contains("account"), "Entity element should be preserved");
    }

    [TestMethod]
    public void ApplyPaging_PreservesDistinctAttribute()
    {
        var fetchWithDistinct =
            "<fetch distinct='true'><entity name='account'><attribute name='name'/></entity></fetch>";

        var result = ApplyPaging(fetchWithDistinct, 1, 100);

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        Assert.AreEqual("true", fetch.Attribute("distinct")?.Value, "distinct attribute should be preserved");
        Assert.AreEqual("1", fetch.Attribute("page")?.Value);
    }

    [TestMethod]
    public void ApplyPaging_PreservesAggregateAttribute()
    {
        var fetchAggregate =
            "<fetch aggregate='true'><entity name='account'><attribute name='accountid' alias='count' aggregate='count'/></entity></fetch>";

        var result = ApplyPaging(fetchAggregate, 1, 5000);

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        Assert.AreEqual("true", fetch.Attribute("aggregate")?.Value, "aggregate attribute should be preserved");
    }

    [TestMethod]
    public void ApplyPaging_OverwritesExistingPageAndCount()
    {
        var fetchWithPageCount =
            "<fetch page='3' count='25'><entity name='account'><attribute name='name'/></entity></fetch>";

        var result = ApplyPaging(fetchWithPageCount, 1, 100);

        var doc = XDocument.Parse(result);
        var fetch = doc.Root!;
        Assert.AreEqual("1", fetch.Attribute("page")?.Value, "Page should be overwritten");
        Assert.AreEqual("100", fetch.Attribute("count")?.Value, "Count should be overwritten");
    }

    [TestMethod]
    public void ApplyPaging_ResultIsValidXml()
    {
        var result = ApplyPaging(BasicFetchXml, 1, 50);

        // Should not throw
        var doc = XDocument.Parse(result);
        Assert.IsNotNull(doc.Root);
    }

    [TestMethod]
    public void ContinuationToken_RoundTrip_ValidatesQueryEnvAndExpiry()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var cookie = "<cookie page=\"1\"><accountid last=\"{11111111-1111-1111-1111-111111111111}\" /></cookie>";
        var token = FetchXmlPagingHelper.CreateContinuationToken(BasicFetchXml, "mcp-dev", "dev.crm.dynamics.com", 2, cookie, now);

        Assert.IsTrue(token.StartsWith("fx1.", StringComparison.Ordinal));
        var ok = FetchXmlPagingHelper.TryParseContinuationToken(
            token, BasicFetchXml, "mcp-dev", "dev.crm.dynamics.com",
            out var payload, out var error, now.AddMinutes(5));

        Assert.IsTrue(ok, error);
        Assert.AreEqual(2, payload.Page);
        Assert.AreEqual(cookie, payload.PagingCookie);
    }

    [TestMethod]
    public void ContinuationToken_RejectsRawCookieWrongQueryWrongEnvAndExpired()
    {
        var now = new DateTimeOffset(2026, 12, 23, 12, 0, 0, TimeSpan.Zero);
        var rawCookie = "<cookie page=\"1\"><accountid last=\"{11111111-1111-1111-1111-111111111111}\" /></cookie>";

        Assert.IsFalse(FetchXmlPagingHelper.TryParseContinuationToken(
            rawCookie, BasicFetchXml, "mcp-dev", "dev.crm.dynamics.com", out _, out var rawErr, now));
        StringAssert.Contains(rawErr, "raw paging-cookie");

        var token = FetchXmlPagingHelper.CreateContinuationToken(BasicFetchXml, "mcp-dev", "dev.crm.dynamics.com", 2, rawCookie, now);

        // Wrong query
        var otherQuery = "<fetch><entity name='contact'><attribute name='fullname'/></entity></fetch>";
        Assert.IsFalse(FetchXmlPagingHelper.TryParseContinuationToken(
            token, otherQuery, "mcp-dev", "dev.crm.dynamics.com", out _, out var queryErr, now.AddMinutes(1)));
        StringAssert.Contains(queryErr, "does not match");

        // Wrong environment
        Assert.IsFalse(FetchXmlPagingHelper.TryParseContinuationToken(
            token, BasicFetchXml, "mcp-prod", "prod.crm.dynamics.com", out _, out var envErr, now.AddMinutes(1)));
        StringAssert.Contains(envErr, "different environment");

        // Expired
        Assert.IsFalse(FetchXmlPagingHelper.TryParseContinuationToken(
            token, BasicFetchXml, "mcp-dev", "dev.crm.dynamics.com", out _, out var expErr, now.AddMinutes(31)));
        StringAssert.Contains(expErr, "expired");

        // Tampered payload (modified page/cookie with original signature)
        var parts = token.Split('.');
        Assert.AreEqual(3, parts.Length);
        var tamperedPayload = parts[1][..^1] + (parts[1][^1] == 'A' ? 'B' : 'A');
        var tamperedToken = $"{parts[0]}.{tamperedPayload}.{parts[2]}";
        Assert.IsFalse(FetchXmlPagingHelper.TryParseContinuationToken(
            tamperedToken, BasicFetchXml, "mcp-dev", "dev.crm.dynamics.com", out _, out var tamperErr, now.AddMinutes(1)));
        StringAssert.Contains(tamperErr, "signature verification failed");

        // Forged unsigned token
        Assert.IsFalse(FetchXmlPagingHelper.TryParseContinuationToken(
            $"{parts[0]}.{parts[1]}", BasicFetchXml, "mcp-dev", "dev.crm.dynamics.com", out _, out var unsignedErr, now.AddMinutes(1)));
        StringAssert.Contains(unsignedErr, "signature");
    }

    [TestMethod]
    public void HasOrderClause_DetectsOrderElement()
    {
        Assert.IsFalse(FetchXmlPagingHelper.HasOrderClause(BasicFetchXml));
        var ordered = "<fetch><entity name='account'><attribute name='name'/><order attribute='name'/></entity></fetch>";
        Assert.IsTrue(FetchXmlPagingHelper.HasOrderClause(ordered));
    }
}
