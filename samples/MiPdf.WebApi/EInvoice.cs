// ZUGFeRD / Factur-X e-invoices of the web API sample: the visible invoice and its EN 16931 XML (UN/CEFACT CII) are made
// from the same request, so that both show the same data (FacturX.CheckConsistency compares them).
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using MiPdf;
using MiPdf.Fonts;
using MiPdf.Graphics;
using MiPdf.Invoicing;
using MiPdf.Layout;

static class EInvoice
{
    static readonly XNamespace Rsm = "urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100";
    static readonly XNamespace Ram = "urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100";
    static readonly XNamespace Udt = "urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100";
    static readonly CultureInfo Display = CultureInfo.GetCultureInfo("en-US");
    static readonly CultureInfo Xml = CultureInfo.InvariantCulture;

    /// <summary>What the request lacks for an EN 16931 invoice with one VAT rate, or null.</summary>
    public static string? Problem(InvoiceRequest invoice)
    {
        if (string.IsNullOrWhiteSpace(invoice.Number)) return "The invoice needs a number.";
        var party = PartyProblem(invoice.Seller, "seller", needsVatId: true) ?? PartyProblem(invoice.Buyer, "buyer", needsVatId: false);
        if (party != null) return party;
        if (invoice.Items!.Any(i => string.IsNullOrWhiteSpace(i.Description) || i.Quantity <= 0 || i.UnitPrice < 0))
            return "Every item needs a description, a quantity above 0 and a unit price of at least 0.";
        if (invoice.VatRate is <= 0 or >= 100) return "vatRate must be above 0 and below 100 (standard rate, VAT category S).";
        if (invoice.Currency is not { Length: 3 } currency || !currency.All(char.IsAsciiLetterUpper)) return "currency must be an ISO 4217 code such as EUR.";
        if (invoice.DueDate < (invoice.IssueDate ?? DateOnly.FromDateTime(DateTime.UtcNow))) return "dueDate must not be before issueDate.";
        return null;
    }

    static string? PartyProblem(Party? party, string role, bool needsVatId)
    {
        if (party == null) return $"An e-invoice needs the {role} (name, street, postCode, city, countryCode).";
        if (new[] { party.Name, party.Street, party.PostCode, party.City }.Any(string.IsNullOrWhiteSpace))
            return $"The {role} needs name, street, postCode and city.";
        if (party.CountryCode is not { Length: 2 } country || !country.All(char.IsAsciiLetterUpper))
            return $"The countryCode of the {role} must be an ISO 3166 code such as DE.";
        if (needsVatId && string.IsNullOrWhiteSpace(party.VatId)) return $"The {role} needs a vatId.";
        return null;
    }

    /// <summary>The invoice as PDF/A-3b with its XML attached (profile EN 16931); <see cref="Problem"/> must be null.</summary>
    public static byte[] Create(InvoiceRequest invoice, PdfFont font)
    {
        var issued = invoice.IssueDate ?? DateOnly.FromDateTime(DateTime.UtcNow);
        var due = invoice.DueDate ?? issued.AddDays(14);
        var lines = invoice.Items!.Select(item => (Item: item, Amount: Round(item.Quantity * item.UnitPrice))).ToList();
        decimal net = lines.Sum(l => l.Amount), vat = Round(net * invoice.VatRate / 100), total = net + vat;
        var (seller, buyer) = (invoice.Seller!, invoice.Buyer!);
        string iban = (invoice.Iban ?? "").Replace(" ", "");
        string Money(decimal amount) => amount.ToString("N2", Display) + " " + invoice.Currency;

        using var pdf = PdfDocument.Create();
        pdf.Info.Title = "Invoice " + invoice.Number;
        using (var layout = new LayoutDocument(pdf, PageSize.A4, new Thickness(50)))
        {
            layout.Footer = page => page.Canvas.DrawText($"Page {page.PageNumber} of {page.TotalPages}", font, 8,
                page.ContentArea.Right, 30, alignment: TextAlignment.Right);
            layout.Add(new Paragraph($"{seller.Name} · {seller.Street} · {seller.PostCode} {seller.City} · VAT ID {seller.VatId}", font, 8) { SpacingAfter = 20 });
            layout.Add(new Paragraph($"{buyer.Name}\n{buyer.Street}\n{buyer.PostCode} {buyer.City}", font, 10) { SpacingAfter = 20 });
            layout.Add(new Paragraph("Invoice " + invoice.Number, font, 16) { SpacingAfter = 4 });
            layout.Add(new Paragraph("Date: " + issued.ToString("yyyy-MM-dd", Xml)
                + (invoice.DeliveryDate is { } delivery ? " · Delivery: " + delivery.ToString("yyyy-MM-dd", Xml) : ""), font, 9) { SpacingAfter = 12 });
            var table = new Table(4, 1, 1.4, 1.4) { Font = font, HeaderFont = font, SpacingAfter = 12 };
            foreach (var header in new[] { "Description", "Quantity", "Unit price", "Amount" }) table.AddHeaderCell(header);
            foreach (var (item, amount) in lines)
            {
                table.AddCell(item.Description);
                table.AddCell(new Cell(item.Quantity.ToString("0.##", Display)) { TextAlignment = TextAlignment.Right });
                table.AddCell(new Cell(Money(item.UnitPrice)) { TextAlignment = TextAlignment.Right });
                table.AddCell(new Cell(Money(amount)) { TextAlignment = TextAlignment.Right });
            }
            foreach (var (label, amount) in new[] { ("Net amount", net), ($"VAT {invoice.VatRate.ToString("0.##", Display)} %", vat), ("Total", total) })
            {
                table.AddCell(new Cell(label, colSpan: 3) { TextAlignment = TextAlignment.Right });
                table.AddCell(new Cell(Money(amount)) { TextAlignment = TextAlignment.Right });
            }
            layout.Add(table);
            layout.Add(new Paragraph("Payable by " + due.ToString("yyyy-MM-dd", Xml) + (iban.Length > 0 ? " to IBAN " + invoice.Iban : "") + ".", font, 10));
        }
        FacturX.Attach(pdf, CrossIndustryInvoice(invoice, issued, due, lines, net, vat, total, iban), FacturXProfile.EN16931);
        return pdf.ToArray();
    }

    static decimal Round(decimal amount) => Math.Round(amount, 2, MidpointRounding.AwayFromZero);

    static string Amount(decimal amount) => amount.ToString("0.00", Xml);

    static XElement Date(XName name, DateOnly date) =>
        new(name, new XElement(Udt + "DateTimeString", new XAttribute("format", "102"), date.ToString("yyyyMMdd", Xml)));

    static XElement TradeParty(XName name, Party party) => new(name,
        new XElement(Ram + "Name", party.Name),
        new XElement(Ram + "PostalTradeAddress",
            new XElement(Ram + "PostcodeCode", party.PostCode),
            new XElement(Ram + "LineOne", party.Street),
            new XElement(Ram + "CityName", party.City),
            new XElement(Ram + "CountryID", party.CountryCode)),
        string.IsNullOrWhiteSpace(party.VatId) ? null
            : new XElement(Ram + "SpecifiedTaxRegistration", new XElement(Ram + "ID", new XAttribute("schemeID", "VA"), party.VatId)));

    /// <summary>The EN 16931 invoice in the syntax of UN/CEFACT CII D16B, as Factur-X and ZUGFeRD 2 attach it.</summary>
    static byte[] CrossIndustryInvoice(InvoiceRequest invoice, DateOnly issued, DateOnly due,
        List<(InvoiceItem Item, decimal Amount)> lines, decimal net, decimal vat, decimal total, string iban)
    {
        string rate = invoice.VatRate.ToString(Xml);
        var root = new XElement(Rsm + "CrossIndustryInvoice",
            new XAttribute(XNamespace.Xmlns + "rsm", Rsm), new XAttribute(XNamespace.Xmlns + "ram", Ram), new XAttribute(XNamespace.Xmlns + "udt", Udt),
            new XElement(Rsm + "ExchangedDocumentContext",
                new XElement(Ram + "GuidelineSpecifiedDocumentContextParameter", new XElement(Ram + "ID", "urn:cen.eu:en16931:2017"))),
            new XElement(Rsm + "ExchangedDocument",
                new XElement(Ram + "ID", invoice.Number),
                new XElement(Ram + "TypeCode", "380"),   // commercial invoice
                Date(Ram + "IssueDateTime", issued)),
            new XElement(Rsm + "SupplyChainTradeTransaction",
                lines.Select((line, index) => new XElement(Ram + "IncludedSupplyChainTradeLineItem",
                    new XElement(Ram + "AssociatedDocumentLineDocument", new XElement(Ram + "LineID", index + 1)),
                    new XElement(Ram + "SpecifiedTradeProduct", new XElement(Ram + "Name", line.Item.Description)),
                    new XElement(Ram + "SpecifiedLineTradeAgreement",
                        new XElement(Ram + "NetPriceProductTradePrice", new XElement(Ram + "ChargeAmount", line.Item.UnitPrice.ToString("0.00##", Xml)))),
                    new XElement(Ram + "SpecifiedLineTradeDelivery",
                        new XElement(Ram + "BilledQuantity", new XAttribute("unitCode", "C62"), line.Item.Quantity.ToString(Xml))),   // C62: one (piece)
                    new XElement(Ram + "SpecifiedLineTradeSettlement",
                        new XElement(Ram + "ApplicableTradeTax",
                            new XElement(Ram + "TypeCode", "VAT"), new XElement(Ram + "CategoryCode", "S"), new XElement(Ram + "RateApplicablePercent", rate)),
                        new XElement(Ram + "SpecifiedTradeSettlementLineMonetarySummation", new XElement(Ram + "LineTotalAmount", Amount(line.Amount)))))),
                new XElement(Ram + "ApplicableHeaderTradeAgreement",
                    TradeParty(Ram + "SellerTradeParty", invoice.Seller!),
                    TradeParty(Ram + "BuyerTradeParty", invoice.Buyer!)),
                new XElement(Ram + "ApplicableHeaderTradeDelivery",
                    invoice.DeliveryDate is { } delivery
                        ? new XElement(Ram + "ActualDeliverySupplyChainEvent", Date(Ram + "OccurrenceDateTime", delivery)) : null),
                new XElement(Ram + "ApplicableHeaderTradeSettlement",
                    new XElement(Ram + "InvoiceCurrencyCode", invoice.Currency),
                    iban.Length == 0 ? null : new XElement(Ram + "SpecifiedTradeSettlementPaymentMeans",
                        new XElement(Ram + "TypeCode", "58"),   // SEPA credit transfer
                        new XElement(Ram + "PayeePartyCreditorFinancialAccount", new XElement(Ram + "IBANID", iban))),
                    new XElement(Ram + "ApplicableTradeTax",
                        new XElement(Ram + "CalculatedAmount", Amount(vat)), new XElement(Ram + "TypeCode", "VAT"),
                        new XElement(Ram + "BasisAmount", Amount(net)), new XElement(Ram + "CategoryCode", "S"),
                        new XElement(Ram + "RateApplicablePercent", rate)),
                    new XElement(Ram + "SpecifiedTradePaymentTerms", Date(Ram + "DueDateDateTime", due)),
                    new XElement(Ram + "SpecifiedTradeSettlementHeaderMonetarySummation",
                        new XElement(Ram + "LineTotalAmount", Amount(net)),
                        new XElement(Ram + "TaxBasisTotalAmount", Amount(net)),
                        new XElement(Ram + "TaxTotalAmount", new XAttribute("currencyID", invoice.Currency), Amount(vat)),
                        new XElement(Ram + "GrandTotalAmount", Amount(total)),
                        new XElement(Ram + "DuePayableAmount", Amount(total))))));
        using var output = new MemoryStream();
        using (var writer = XmlWriter.Create(output, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
            new XDocument(root).Save(writer);
        return output.ToArray();
    }
}
