using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MiPdf.Text;

namespace MiPdf.Invoicing;

/// <summary>A value of the embedded invoice XML that was not found in the visible text of the PDF.</summary>
/// <param name="BusinessTerm">The EN 16931 business term, e.g. "BT-112".</param>
/// <param name="Name">The name of the business term.</param>
/// <param name="Value">The value as it appears in the XML.</param>
public sealed record FacturXFinding(string BusinessTerm, string Name, string Value)
{
    /// <summary>Returns a readable message, e.g. <c>Invoice number (BT-1) "R-123" was not found in the visible invoice.</c></summary>
    public override string ToString() => LogText.Escape($"{Name} ({BusinessTerm}) \"{Value}\" was not found in the visible invoice.");
}

public static partial class FacturX
{
    private static readonly TimeSpan MatchTimeout = TimeSpan.FromSeconds(2);

    private static readonly CultureInfo[] DateCultures =
        { CultureInfo.GetCultureInfo("de-DE"), CultureInfo.GetCultureInfo("de-AT"), CultureInfo.GetCultureInfo("en-US"), CultureInfo.GetCultureInfo("fr-FR") };

    private static readonly string[] DateFormats =
    {
        "dd.MM.yyyy", "d.M.yyyy", "dd.MM.yy", "yyyy-MM-dd", "dd/MM/yyyy", "d/M/yyyy", "MM/dd/yyyy", "M/d/yyyy", "dd-MM-yyyy",
        "d. MMMM yyyy", "d MMMM yyyy", "MMMM d, yyyy", "d MMM yyyy", "MMM d, yyyy",
    };

    /// <summary>
    /// Checks whether the key values of the embedded invoice XML appear in the visible text of the PDF: invoice number
    /// (BT-1), issue date (BT-2), payment due date (BT-9), buyer reference (BT-10, the Leitweg-ID of an XRechnung),
    /// seller and buyer name (BT-27, BT-44), seller VAT identifier and tax number (BT-31, BT-32), payment reference
    /// (BT-83), IBAN and BIC of the payee (BT-84, BT-86) and the totals (BT-109, BT-110, BT-112, BT-115). Returns the
    /// values that were not found; an empty list means the visible invoice is consistent with the XML as far as this
    /// check can tell.
    /// </summary>
    /// <remarks>
    /// This is a plausibility check, not a validation: a PDF has no semantic structure, so a value counts as found if it
    /// appears anywhere in the text. Common formats are recognised – grouped IBANs and VAT identifiers, amounts with two
    /// decimals in German, English and Swiss notation, numeric dates and German, English and French month names. The
    /// due date also counts as found as a term in days from the issue date ("zahlbar innerhalb von 14 Tagen", "30 days",
    /// "30 jours"), a BIC with and without the branch code XXX, a name of several lines if each line appears, and the
    /// total VAT as the VAT amounts of the rates that add up to it. Of the VAT identifier and the tax number one is enough:
    /// a German invoice may state the tax number instead of the VAT identifier (§ 14 (4) UStG); both are reported if
    /// neither appears. The account of the buyer debited by direct debit (BT-91) is not checked, as invoices show it
    /// masked. For incoming invoices the XML is legally binding; a value that differs in the PDF (for example another
    /// IBAN or payment reference) is a reason to look closer. Scanned invoices without a text layer report every value.
    /// </remarks>
    /// <exception cref="PdfException">The document contains no Factur-X/ZUGFeRD invoice, or its XML is not well-formed.</exception>
    public static IReadOnlyList<FacturXFinding> CheckConsistency(PdfDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var xml = GetInvoiceXml(document) ?? throw new PdfException("The document contains no Factur-X/ZUGFeRD invoice.");
        XDocument invoice;
        try
        {
            invoice = Parse(xml, nameof(document));
        }
        catch (ArgumentException ex)
        {
            throw new PdfException("The embedded invoice is not well-formed XML.", ex);
        }

        string text = PdfTextExtractor.ExtractText(document);
        var findings = new List<FacturXFinding>();
        var root = invoice.Root;
        var header = Element(root, "ExchangedDocument", "HeaderExchangedDocument");
        var transaction = Element(root, "SupplyChainTradeTransaction", "SpecifiedSupplyChainTradeTransaction");
        var agreement = Element(transaction, "ApplicableHeaderTradeAgreement", "ApplicableSupplyChainTradeAgreement");
        var settlement = Element(transaction, "ApplicableHeaderTradeSettlement", "ApplicableSupplyChainTradeSettlement");
        var seller = root?.Descendants().FirstOrDefault(e => e.Name.LocalName == "SellerTradeParty");
        var buyer = root?.Descendants().FirstOrDefault(e => e.Name.LocalName == "BuyerTradeParty");

        void CheckText(string term, string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value) && !ContainsIdentifier(text, value.Trim()))
                findings.Add(new FacturXFinding(term, name, value.Trim()));
        }

        // values of all elements with this local name below the parent, each once
        IEnumerable<string> Values(XElement? parent, string localName) => parent?.Descendants()
            .Where(e => e.Name.LocalName == localName).Select(e => e.Value.Trim()).Where(v => v.Length > 0).Distinct() ?? [];

        CheckText("BT-1", "Invoice number", Element(header, "ID")?.Value);

        var issueDate = Element(Element(header, "IssueDateTime"), "DateTimeString")?.Value.Trim();
        if (!string.IsNullOrEmpty(issueDate) && !ContainsDate(text, issueDate))
            findings.Add(new FacturXFinding("BT-2", "Invoice issue date", issueDate));

        foreach (var terms in settlement?.Elements().Where(e => e.Name.LocalName == "SpecifiedTradePaymentTerms") ?? [])
            foreach (var due in Values(Element(terms, "DueDateDateTime"), "DateTimeString"))
                if (!ContainsDate(text, due) && !ContainsTermInDays(text, issueDate, due))
                    findings.Add(new FacturXFinding("BT-9", "Payment due date", due));

        // a name of several lines ("Herrn\nMax Mustermann") counts as found if each line appears: the invoice may show
        // other text between them ("Name: Max Mustermann") or set them in columns
        void CheckName(string term, string name, string? value)
        {
            if (string.IsNullOrWhiteSpace(value)) return;
            var lines = value.Split('\n', '\r').Select(l => l.Trim()).Where(l => l.Length > 0);
            if (!lines.All(line => ContainsIdentifier(text, line)))
                findings.Add(new FacturXFinding(term, name, value.Trim()));
        }

        CheckText("BT-10", "Buyer reference", Element(agreement, "BuyerReference")?.Value);
        CheckName("BT-27", "Seller name", Element(seller, "Name")?.Value);
        CheckName("BT-44", "Buyer name", Element(buyer, "Name")?.Value);

        // a German invoice states the VAT identifier or the tax number (§ 14 (4) UStG): one of them is enough
        var registrations = seller?.Elements().Where(e => e.Name.LocalName == "SpecifiedTaxRegistration").Select(r => Element(r, "ID")).ToList() ?? [];
        var taxIds = new[] { ("BT-31", "Seller VAT identifier", "VA"), ("BT-32", "Seller tax registration identifier", "FC") }
            .Select(t => (Term: t.Item1, Name: t.Item2, Value: registrations.FirstOrDefault(id => (string?)id?.Attribute("schemeID") == t.Item3)?.Value.Trim()))
            .Where(t => !string.IsNullOrEmpty(t.Value)).ToList();
        if (!taxIds.Any(t => ContainsIdentifier(text, t.Value!)))
            findings.AddRange(taxIds.Select(t => new FacturXFinding(t.Term, t.Name, t.Value!)));

        CheckText("BT-83", "Remittance information", Element(settlement, "PaymentReference")?.Value);
        // the payee's account; the buyer's account debited by direct debit (BT-91, PayerPartyDebtorFinancialAccount) is
        // usually shown masked
        foreach (var account in settlement?.Descendants().Where(e => e.Name.LocalName == "PayeePartyCreditorFinancialAccount") ?? [])
            foreach (var iban in Values(account, "IBANID"))
                CheckText("BT-84", "Payment account identifier (IBAN)", iban);
        foreach (var bank in settlement?.Descendants().Where(e => e.Name.LocalName == "PayeeSpecifiedCreditorFinancialInstitution") ?? [])
            foreach (var bic in Values(bank, "BICID"))
                if (!ContainsBic(text, bic)) findings.Add(new FacturXFinding("BT-86", "Payment service provider identifier (BIC)", bic));

        string? currency = root?.Descendants().FirstOrDefault(e => e.Name.LocalName == "InvoiceCurrencyCode")?.Value.Trim();
        void CheckAmount(string term, string name, string localName, Func<decimal, bool>? foundOtherwise = null)
        {
            var candidates = root?.Descendants().Where(e => e.Name.LocalName == localName).ToList() ?? [];
            // BT-111 (VAT in accounting currency) uses the same element; prefer the one in the invoice currency
            var element = candidates.FirstOrDefault(e => currency == null || (string?)e.Attribute("currencyID") is null || (string?)e.Attribute("currencyID") == currency)
                ?? candidates.FirstOrDefault();
            if (element == null) return;
            string value = element.Value.Trim();
            if (!decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var amount)
                || (!ContainsAmount(text, amount) && foundOtherwise?.Invoke(amount) != true))
                findings.Add(new FacturXFinding(term, name, value));
        }

        // an invoice with several VAT rates may show only the VAT amount of each rate (BT-117): the total counts as
        // found if each of them appears and they add up to it
        bool VatAmountsPerRateFound(decimal total)
        {
            var perRate = new List<decimal>();
            foreach (var tax in settlement?.Elements().Where(e => e.Name.LocalName == "ApplicableTradeTax") ?? [])
            {
                if (!decimal.TryParse(Element(tax, "CalculatedAmount")?.Value.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var vat))
                    return false;
                perRate.Add(vat);
            }
            return perRate.Count > 1 && perRate.Sum() == total && perRate.All(vat => ContainsAmount(text, vat));
        }

        CheckAmount("BT-109", "Invoice total amount without VAT", "TaxBasisTotalAmount");
        CheckAmount("BT-110", "Invoice total VAT amount", "TaxTotalAmount", VatAmountsPerRateFound);
        CheckAmount("BT-112", "Invoice total amount with VAT", "GrandTotalAmount");
        CheckAmount("BT-115", "Amount due for payment", "DuePayableAmount");
        return findings;
    }

    /// <summary>Finds a value case-insensitively, ignoring whitespace inside it (grouped IBANs, "DE 123 456 789").</summary>
    private static bool ContainsIdentifier(string text, string value)
    {
        var chars = value.Where(c => !char.IsWhiteSpace(c)).Select(c => Regex.Escape(c.ToString()));
        string pattern = @"(?<![\p{L}\p{N}])" + string.Join(@"\s*", chars) + @"(?![\p{L}\p{N}])";
        return IsMatch(text, pattern);
    }

    /// <summary>Finds a CII date (format 102, yyyyMMdd) in common numeric and written forms.</summary>
    private static bool ContainsDate(string text, string value)
    {
        if (!DateTime.TryParseExact(value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date))
            return ContainsIdentifier(text, value);
        var forms = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { value };
        foreach (var culture in DateCultures)
            foreach (var format in DateFormats)
                forms.Add(date.ToString(format, culture));
        return forms.Any(form => IsMatch(text, @"(?<![\p{L}\p{N}])" + Regex.Escape(form).Replace(@"\ ", @"\s*") + @"(?![\p{L}\p{N}])"));
    }

    /// <summary>
    /// Finds the due date as a term in days from the issue date (both CII format 102): 20261116 after 20261102 matches
    /// "zahlbar innerhalb von 14 Tagen", "14 Tage netto", "net 14 days" and "14 jours".
    /// </summary>
    private static bool ContainsTermInDays(string text, string? issueValue, string dueValue)
    {
        if (!DateTime.TryParseExact(issueValue, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var issue)
            || !DateTime.TryParseExact(dueValue, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due))
            return false;
        int days = (due - issue).Days;
        return days > 0 && IsMatch(text, @"(?<![\p{L}\p{N}])" + days.ToString(CultureInfo.InvariantCulture) +
            @"\s*(?:tag(?:e|en)?|tg\.?|days?|jours?)(?![\p{L}])");
    }

    /// <summary>Finds a BIC also without or with the branch code XXX of the head office (COBADEFF, COBADEFFXXX).</summary>
    private static bool ContainsBic(string text, string bic) =>
        ContainsIdentifier(text, bic)
        || bic.Length == 11 && bic.EndsWith("XXX", StringComparison.OrdinalIgnoreCase) && ContainsIdentifier(text, bic[..8])
        || bic.Length == 8 && ContainsIdentifier(text, bic + "XXX");

    /// <summary>
    /// Finds an amount with two (or more) decimals, with or without thousands separators: 1190.00 matches
    /// "1.190,00", "1,190.00", "1 190,00", "1'190.00" and "1190,00", but not "11.190,00".
    /// </summary>
    private static bool ContainsAmount(string text, decimal amount)
    {
        string digits = Math.Abs(amount).ToString(Math.Round(amount, 2) == amount ? "0.00" : "0.00########", CultureInfo.InvariantCulture);
        int dot = digits.IndexOf('.');
        string integer = digits[..dot], fraction = digits[(dot + 1)..];
        var groups = new List<string>();
        for (int end = integer.Length; end > 0; end -= 3) groups.Insert(0, integer[Math.Max(0, end - 3)..end]);
        var sb = new StringBuilder(@"(?<![\d.,'’])");
        sb.Append(string.Join(@"[.,'’\s]?", groups)).Append("[.,]").Append(fraction).Append(@"(?!\d)");
        return IsMatch(text, sb.ToString());
    }

    private static bool IsMatch(string text, string pattern)
    {
        try
        {
            return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, MatchTimeout);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }
}
