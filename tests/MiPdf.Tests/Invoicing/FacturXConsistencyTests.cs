using System.Text;
using MiPdf.Fonts;
using MiPdf.Invoicing;

namespace MiPdf.Tests.Invoicing;

public class FacturXConsistencyTests
{
    private const string En16931 = """
        <?xml version="1.0" encoding="UTF-8"?>
        <rsm:CrossIndustryInvoice xmlns:rsm="urn:un:unece:uncefact:data:standard:CrossIndustryInvoice:100"
            xmlns:ram="urn:un:unece:uncefact:data:standard:ReusableAggregateBusinessInformationEntity:100"
            xmlns:udt="urn:un:unece:uncefact:data:standard:UnqualifiedDataType:100">
          <rsm:ExchangedDocumentContext>
            <ram:GuidelineSpecifiedDocumentContextParameter><ram:ID>{0}</ram:ID></ram:GuidelineSpecifiedDocumentContextParameter>
          </rsm:ExchangedDocumentContext>
          <rsm:ExchangedDocument>
            <ram:ID>2026-0042</ram:ID>
            <ram:TypeCode>380</ram:TypeCode>
            <ram:IssueDateTime><udt:DateTimeString format="102">20261102</udt:DateTimeString></ram:IssueDateTime>
          </rsm:ExchangedDocument>
          <rsm:SupplyChainTradeTransaction>
            <ram:ApplicableHeaderTradeAgreement>
              <ram:SellerTradeParty>
                <ram:Name>Example Seller GmbH</ram:Name>
                <ram:SpecifiedTaxRegistration><ram:ID schemeID="FC">201/113/40209</ram:ID></ram:SpecifiedTaxRegistration>
                <ram:SpecifiedTaxRegistration><ram:ID schemeID="VA">DE123456789</ram:ID></ram:SpecifiedTaxRegistration>
              </ram:SellerTradeParty>
              <ram:BuyerTradeParty><ram:Name>Example Buyer AG</ram:Name></ram:BuyerTradeParty>
            </ram:ApplicableHeaderTradeAgreement>
            <ram:ApplicableHeaderTradeDelivery/>
            <ram:ApplicableHeaderTradeSettlement>
              <ram:InvoiceCurrencyCode>EUR</ram:InvoiceCurrencyCode>
              <ram:SpecifiedTradeSettlementPaymentMeans>
                <ram:TypeCode>58</ram:TypeCode>
                <ram:PayeePartyCreditorFinancialAccount><ram:IBANID>DE02120300000000202051</ram:IBANID></ram:PayeePartyCreditorFinancialAccount>
              </ram:SpecifiedTradeSettlementPaymentMeans>
              <ram:SpecifiedTradeSettlementHeaderMonetarySummation>
                <ram:LineTotalAmount>1000.00</ram:LineTotalAmount>
                <ram:TaxBasisTotalAmount>1000.00</ram:TaxBasisTotalAmount>
                <ram:TaxTotalAmount currencyID="EUR">190.00</ram:TaxTotalAmount>
                <ram:GrandTotalAmount>1190.00</ram:GrandTotalAmount>
                <ram:DuePayableAmount>1190.00</ram:DuePayableAmount>
              </ram:SpecifiedTradeSettlementHeaderMonetarySummation>
            </ram:ApplicableHeaderTradeSettlement>
          </rsm:SupplyChainTradeTransaction>
        </rsm:CrossIndustryInvoice>
        """;

    internal static byte[] Xml(string guideline = "urn:cen.eu:en16931:2017") => Encoding.UTF8.GetBytes(En16931.Replace("{0}", guideline));

    /// <summary>
    /// The invoice with payment data: Leitweg-ID (BT-10), payment reference (BT-83), BIC (BT-86), the buyer's account
    /// for a direct debit (BT-91) and a due date 14 days after the issue date (BT-9).
    /// </summary>
    private static byte[] PaymentXml() => Encoding.UTF8.GetBytes(En16931.Replace("{0}", "urn:cen.eu:en16931:2017")
        .Replace("<ram:ApplicableHeaderTradeAgreement>",
            "<ram:ApplicableHeaderTradeAgreement><ram:BuyerReference>04011000-12345-34</ram:BuyerReference>")
        .Replace("<ram:InvoiceCurrencyCode>", "<ram:PaymentReference>RE 2026-0042 KD 4711</ram:PaymentReference><ram:InvoiceCurrencyCode>")
        .Replace("<ram:TypeCode>58</ram:TypeCode>",
            "<ram:TypeCode>59</ram:TypeCode><ram:PayerPartyDebtorFinancialAccount><ram:IBANID>DE75512108001245126199</ram:IBANID></ram:PayerPartyDebtorFinancialAccount>")
        .Replace("</ram:PayeePartyCreditorFinancialAccount>",
            "</ram:PayeePartyCreditorFinancialAccount><ram:PayeeSpecifiedCreditorFinancialInstitution><ram:BICID>COBADEFFXXX</ram:BICID></ram:PayeeSpecifiedCreditorFinancialInstitution>")
        .Replace("<ram:SpecifiedTradeSettlementHeaderMonetarySummation>",
            "<ram:SpecifiedTradePaymentTerms><ram:DueDateDateTime><udt:DateTimeString format=\"102\">20261116</udt:DateTimeString></ram:DueDateDateTime></ram:SpecifiedTradePaymentTerms><ram:SpecifiedTradeSettlementHeaderMonetarySummation>"));

    private static readonly string[] GermanInvoice =
    {
        "Example Seller GmbH - USt-IdNr. DE 123 456 789",
        "Example Buyer AG",
        "Rechnung Nr. 2026-0042 vom 02.11.2026",
        "Netto 1.000,00 EUR",
        "USt 19 % 190,00 EUR",
        "Gesamtbetrag 1.190,00 EUR",
    };

    private const string Iban = "IBAN DE02 1203 0000 0000 2020 51";

    /// <summary>A visible invoice with the given lines, the XML embedded, saved and reopened.</summary>
    private static PdfDocument Invoice(params string[] lines) => Invoice(Xml(), lines);

    private static PdfDocument Invoice(byte[] xml, params string[] lines)
    {
        var doc = PdfDocument.Create();
        using (var canvas = doc.AddPage().GetCanvas())
            for (int i = 0; i < lines.Length; i++)
                canvas.DrawText(lines[i], PdfStandardFont.Helvetica, 10, 72, 760 - i * 16);
        FacturX.Attach(doc, xml, FacturXProfile.EN16931);
        return PdfDocument.Open(doc.ToArray());
    }

    [Fact]
    public void PaymentDataOfADirectDebitAreFound()
    {
        // the buyer's IBAN is masked, as on most direct debit invoices, and not checked
        var doc = Invoice(PaymentXml(), [.. GermanInvoice,
            "Leitweg-ID: 04011000-12345-34",
            "Der Betrag wird innerhalb von 14 Tagen von Ihrem Konto DE75 **** **** **** 6199 eingezogen.",
            "Verwendungszweck: RE 2026-0042 KD 4711",
            "Unser Konto: IBAN DE02 1203 0000 0000 2020 51, BIC COBADEFF"]);
        Assert.Empty(FacturX.CheckConsistency(doc));
    }

    [Fact]
    public void DifferingPaymentDataAreReported()
    {
        var doc = Invoice(PaymentXml(), [.. GermanInvoice,
            "Zahlbar innerhalb von 30 Tagen.",
            "Verwendungszweck: RE 2026-0042 KD 4712",
            "IBAN DE02 1203 0000 0000 2020 51, BIC DEUTDEFF"]);
        Assert.Equal(new[] { "BT-9", "BT-10", "BT-83", "BT-86" }, FacturX.CheckConsistency(doc).Select(f => f.BusinessTerm));
    }

    [Theory]
    [InlineData("Fällig am 16.11.2026")]
    [InlineData("Payable by November 16, 2026")]
    [InlineData("14 Tage netto")]
    [InlineData("zahlbar binnen 14 Tg. ohne Abzug")]
    [InlineData("Net 14 days")]
    [InlineData("Paiement à 14 jours")]
    public void TheDueDateIsFoundAsADateOrATermInDays(string line)
    {
        var findings = FacturX.CheckConsistency(Invoice(PaymentXml(), [.. GermanInvoice, line]));
        Assert.DoesNotContain(findings, f => f.BusinessTerm == "BT-9");
        Assert.Contains(FacturX.CheckConsistency(Invoice(PaymentXml(), [.. GermanInvoice, "114 Tage"])), f => f.BusinessTerm == "BT-9");
    }

    [Fact]
    public void TheVatIdentifierOrTheTaxNumberIsEnough()
    {
        string[] withoutTaxIds = [.. GermanInvoice.Skip(1), "Example Seller GmbH"];
        Assert.DoesNotContain(FacturX.CheckConsistency(Invoice([.. withoutTaxIds, "Steuernummer 201/113/40209"])),
            f => f.BusinessTerm is "BT-31" or "BT-32");
        Assert.Equal(new[] { "BT-31", "BT-32" }, FacturX.CheckConsistency(Invoice(withoutTaxIds))
            .Select(f => f.BusinessTerm).Where(t => t is "BT-31" or "BT-32"));
    }

    [Theory]
    // Factur-X and ZUGFeRD 2.1 and later, as an element and as an attribute
    [InlineData(FacturX.NamespaceUri, "<fx:ConformanceLevel>EN 16931</fx:ConformanceLevel>", FacturXProfile.EN16931)]
    [InlineData(FacturX.NamespaceUri, "<fx:ConformanceLevel>basic wl</fx:ConformanceLevel>", FacturXProfile.BasicWL)]
    [InlineData(FacturX.NamespaceUri, "", FacturXProfile.XRechnung, "fx:ConformanceLevel=\"XRECHNUNG\"")]
    [InlineData("urn:zugferd:pdfa:CrossIndustryDocument:invoice:2p0#", "<fx:ConformanceLevel>EN16931</fx:ConformanceLevel>", FacturXProfile.EN16931)]
    [InlineData("urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#", "<fx:ConformanceLevel>COMFORT</fx:ConformanceLevel>", FacturXProfile.EN16931)]
    [InlineData("urn:ferd:pdfa:CrossIndustryDocument:invoice:1p0#", "", FacturXProfile.Extended, "fx:ConformanceLevel=\"EXTENDED\"")]
    [InlineData("urn:example:other#", "<fx:ConformanceLevel>EN 16931</fx:ConformanceLevel>", null)]
    [InlineData(FacturX.NamespaceUri, "<fx:ConformanceLevel>PREMIUM</fx:ConformanceLevel>", null)]
    public void TheProfileIsReadFromTheMetadataOfEveryZugferdVersion(string ns, string element, FacturXProfile? expected, string attribute = "")
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        doc.SetXmpMetadata(Encoding.UTF8.GetBytes(
            "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\">" +
            "<rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">" +
            $"<rdf:Description rdf:about=\"\" xmlns:fx=\"{ns}\" {attribute}><fx:DocumentType>INVOICE</fx:DocumentType>{element}</rdf:Description>" +
            "</rdf:RDF></x:xmpmeta><?xpacket end=\"w\"?>"));
        using var reopened = PdfDocument.Open(doc.ToArray());
        Assert.Equal(expected, FacturX.GetProfile(reopened));
    }

    [Fact]
    public void ConsistentGermanInvoiceHasNoFindings()
    {
        var doc = Invoice(
            "Example Seller GmbH - USt-IdNr. DE 123 456 789",
            "Example Buyer AG",
            "Rechnung Nr. 2026-0042 vom 02.11.2026",
            "Netto 1.000,00 EUR",
            "USt 19 % 190,00 EUR",
            "Gesamtbetrag 1.190,00 EUR",
            "Zahlbar: 1.190,00 EUR auf IBAN DE02 1203 0000 0000 2020 51");
        Assert.Empty(FacturX.CheckConsistency(doc));
    }

    [Fact]
    public void ConsistentEnglishInvoiceHasNoFindings()
    {
        var doc = Invoice(
            "EXAMPLE SELLER GMBH, VAT ID DE123456789",
            "Bill to: Example Buyer AG",
            "Invoice 2026-0042, November 2, 2026",
            "Subtotal 1,000.00 VAT 190.00 Total 1,190.00",
            "Amount due 1190.00 - IBAN DE02120300000000202051");
        Assert.Empty(FacturX.CheckConsistency(doc));
    }

    [Fact]
    public void DifferingValuesAreReported()
    {
        var doc = Invoice(
            "Example Seller GmbH - USt-IdNr. DE 123 456 789",
            "Example Buyer AG",
            "Rechnung Nr. 2026-00421 vom 3. November 2026",
            "Netto 1.000,00 EUR",
            "Gesamtbetrag 1.190,00 EUR",
            "IBAN DE89 3704 0044 0532 0130 00");
        var findings = FacturX.CheckConsistency(doc);
        // the VAT amount 190,00 must not be found inside 1.190,00, and 2026-0042 not inside 2026-00421
        Assert.Equal(new[] { "BT-1", "BT-2", "BT-84", "BT-110" }, findings.Select(f => f.BusinessTerm));
        Assert.Contains("DE02120300000000202051", findings.Single(f => f.BusinessTerm == "BT-84").ToString());
    }

    [Fact]
    public void WrittenDatesAreRecognised()
    {
        Assert.DoesNotContain(FacturX.CheckConsistency(Invoice("2. November 2026")), f => f.BusinessTerm == "BT-2");
        Assert.DoesNotContain(FacturX.CheckConsistency(Invoice("2 nov. 2026")), f => f.BusinessTerm == "BT-2");
        Assert.DoesNotContain(FacturX.CheckConsistency(Invoice("2026-11-02")), f => f.BusinessTerm == "BT-2");
        Assert.Contains(FacturX.CheckConsistency(Invoice("12.11.2026")), f => f.BusinessTerm == "BT-2");
    }

    [Fact]
    public void DocumentWithoutInvoiceThrows()
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        Assert.Throws<PdfException>(() => FacturX.CheckConsistency(doc));
    }

    [Fact]
    public void ANameOfSeveralLinesIsFoundLineByLine()
    {
        // ZUGFeRD samples: "Herrn\nMax Mustermann" shown as "Herrn" and "Name: Max Mustermann"
        var xml = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Xml()).Replace("Example Buyer AG", "Herrn\nMax Mustermann"));
        string[] Lines(string name) => [.. GermanInvoice.Where(l => l != "Example Buyer AG"), "Herrn", "Name: " + name, Iban];
        Assert.Empty(FacturX.CheckConsistency(Invoice(xml, Lines("Max Mustermann"))));
        Assert.Equal("BT-44", FacturX.CheckConsistency(Invoice(xml, Lines("Moritz Mustermann"))).Single().BusinessTerm);
    }

    [Fact]
    public void TheTotalVatIsFoundAsTheAmountsOfTheRates()
    {
        // an invoice with two VAT rates that shows only the VAT of each rate (BT-117), not their sum
        var xml = Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(Xml()).Replace("<ram:SpecifiedTradeSettlementHeaderMonetarySummation>",
            "<ram:ApplicableTradeTax><ram:CalculatedAmount>70.00</ram:CalculatedAmount></ram:ApplicableTradeTax>" +
            "<ram:ApplicableTradeTax><ram:CalculatedAmount>120.00</ram:CalculatedAmount></ram:ApplicableTradeTax>" +
            "<ram:SpecifiedTradeSettlementHeaderMonetarySummation>"));
        string[] Lines(string vat19) => [.. GermanInvoice.Where(l => !l.StartsWith("USt")), "USt 7 % 70,00 EUR", "USt 19 % " + vat19 + " EUR", Iban];
        Assert.Empty(FacturX.CheckConsistency(Invoice(xml, Lines("120,00"))));
        Assert.Equal("BT-110", FacturX.CheckConsistency(Invoice(xml, Lines("121,00"))).Single().BusinessTerm);
    }

    [Theory]
    [InlineData("urn:ferd:CrossIndustryDocument:invoice:1p0:basic", FacturXProfile.Basic)]
    [InlineData("urn:ferd:CrossIndustryDocument:invoice:1p0:comfort", FacturXProfile.EN16931)]
    [InlineData("urn:ferd:CrossIndustryDocument:invoice:1p0:extended", FacturXProfile.Extended)]
    [InlineData("urn:factur-x.eu:1p0:minimum", FacturXProfile.Minimum)]
    [InlineData("urn:factur-x.eu:1p0:basicwl", FacturXProfile.BasicWL)]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:factur-x.eu:1p0:basic", FacturXProfile.Basic)]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:zugferd.de:2p0:basic", FacturXProfile.Basic)]
    [InlineData("urn:cen.eu:en16931:2017", FacturXProfile.EN16931)]
    [InlineData("urn:cen.eu:en16931:2017#conformant#urn:factur-x.eu:1p0:extended", FacturXProfile.Extended)]
    [InlineData("urn:cen.eu:en16931:2017#compliant#urn:xeinkauf.de:kosit:xrechnung_3.0", FacturXProfile.XRechnung)]
    public void ProfileIsDetectedFromTheGuidelineId(string guideline, FacturXProfile expected)
    {
        Assert.Equal(expected, FacturX.DetectProfile(Xml(guideline)));
        Assert.Null(FacturX.DetectProfile(Xml("urn:example:unknown")));
    }

    [Fact]
    public void AttachRejectsAProfileThatContradictsTheXml()
    {
        var doc = PdfDocument.Create();
        doc.AddPage();
        var ex = Assert.Throws<ArgumentException>(() => FacturX.Attach(doc, Xml("urn:factur-x.eu:1p0:minimum"), FacturXProfile.EN16931));
        Assert.Contains("MINIMUM", ex.Message);
        Assert.Null(doc.GetAttachment("factur-x.xml"));
        FacturX.Attach(doc, Xml("urn:factur-x.eu:1p0:minimum"), FacturXProfile.Minimum);
        FacturX.Attach(doc, Xml("urn:example:unknown"), FacturXProfile.EN16931);   // unknown IDs are not judged
        Assert.NotNull(doc.GetAttachment("factur-x.xml"));
    }
}
