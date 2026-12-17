# miPDFlib web API sample

A minimal ASP.NET Core API that creates, signs and validates PDF documents with miPDFlib, and creates and checks
ZUGFeRD / Factur-X e-invoices.

| Endpoint | Input | Output |
|---|---|---|
| `POST /invoices` | invoice as JSON | invoice PDF |
| `POST /invoices?format=zugferd` | invoice with seller and buyer as JSON ([example](zugferd-invoice.json)) | ZUGFeRD / Factur-X e-invoice: PDF/A-3b with the XML of EN 16931 attached |
| `POST /einvoices/check` | e-invoice upload (`file`) | JSON: the profile the metadata declares and that of the XML, the business terms of the XML the pages do not show, PDF/A-3b issues |
| `POST /sign` | PDF upload (`file`), optional `?reason=`, header `X-Api-Key` | signed PDF (PAdES, with time-stamp if configured) |
| `POST /validate` | PDF upload (`file`) | signature report as JSON: overall verdict and its reason, integrity, trust of the certificate chain, changes after signing, level, algorithms, whether one is weak and whether a quantum computer could break it |

## Run

```bash
dotnet run --project samples/MiPdf.WebApi --urls http://localhost:8080
```

or with Docker (from the repository root):

```bash
docker build -f samples/MiPdf.WebApi/Dockerfile -t mipdflib-webapi .
docker run --rm -p 8080:8080 mipdflib-webapi
```

## Try it

```bash
curl -X POST http://localhost:8080/invoices -H "Content-Type: application/json" -o invoice.pdf \
  -d '{"number":"2026-0042","customer":"Example Buyer AG","items":[{"description":"Consulting","quantity":10,"unitPrice":100}]}'

curl -X POST "http://localhost:8080/invoices?format=zugferd" -H "Content-Type: application/json" -o e-invoice.pdf \
  --data @samples/MiPdf.WebApi/zugferd-invoice.json

curl -X POST http://localhost:8080/einvoices/check -F "file=@e-invoice.pdf"

curl -X POST "http://localhost:8080/sign?reason=Approved" -H "X-Api-Key: $API_KEY" -F "file=@invoice.pdf" -o invoice-signed.pdf

curl -X POST http://localhost:8080/validate -F "file=@invoice-signed.pdf"
```

## E-invoices

`/invoices?format=zugferd` makes the visible invoice and its XML (UN/CEFACT CII, profile EN 16931) from the same
request, so both show the same data. The request needs `seller` and `buyer` with name, street, post code, city and
country code, the VAT identifier of the seller (`vatId`), and one VAT rate for all items (`vatRate`, default 19,
category S). `issueDate` defaults to today and `dueDate` to 14 days later; `deliveryDate`, `iban` (SEPA credit
transfer) and `currency` (default EUR) are optional. Quantities are in pieces (unit code C62). In CI the invoice of
[zugferd-invoice.json](zugferd-invoice.json) is created with this API and validated with Mustang (PDF/A-3 and the
rules of EN 16931).

PDF/A embeds the fonts of the document, so the e-invoice needs a TrueType font: `Invoice:FontPath`, else Arial of
Windows or DejaVu Sans of Linux (package `fonts-dejavu-core`). The Docker image has none; mount one:

```bash
docker run --rm -p 8080:8080 -v /usr/share/fonts/truetype/dejavu:/fonts:ro \
  -e Invoice__FontPath=/fonts/DejaVuSans.ttf mipdflib-webapi
```

Without a font, `format=zugferd` answers 501. `/einvoices/check` reads ZUGFeRD 1.0 and 2, Factur-X and XRechnung
invoices; `findings` lists the amounts, dates, names, IBAN, VAT identifier and other terms of the XML that the text of
the pages does not contain, with the values as the document gives them (escape them before showing them in HTML).

## Configuration

Without configuration the API signs with a self-signed demo certificate, and `/sign` is open to everyone (both logged
as warnings; leave out the `X-Api-Key` header then). For real signatures set the certificate, an API key and, for
PAdES B-T, a time-stamp authority – as environment variables, for example:

```bash
docker run --rm -p 8080:8080 -v /path/to/certs:/certs:ro \
  -e Signing__PfxPath=/certs/signer.pfx -e Signing__PfxPassword=... \
  -e Api__Key=... \
  -e Signing__TimestampUrl=http://timestamp.digicert.com \
  mipdflib-webapi
```

With a certificate but without `Api:Key` the API does not start: anyone could have documents signed with the
certificate. `/sign` compares the `X-Api-Key` header with the key before the upload is read and answers 401
otherwise. Use a long random key, for example `openssl rand -base64 32`.

`/validate` checks the certificate chains against the trust store of the machine (in the Docker image: the CA
certificates of the image), at the time of validation unless a time-stamp of a trusted authority proves an earlier
time. The demo certificate is not trusted, so its signatures are reported with `"isCertificateTrusted": false` and
`"verdict": "Indeterminate"` (`"verdictReason": "CertificateNotTrusted"`). Nothing is downloaded for the certificates
of an uploaded document, so revocation is checked only with the validation data stored in it: only signatures with
such data (PAdES B-LT and B-LTA) can get `"verdict": "Passed"`. `"hasWeakAlgorithm": true` means that the signature
or its time-stamp uses SHA-1, MD5 or a key that is too short (RSA and DSA under 2,048 bits, elliptic curves under 256
bits); `errors` says which. `"hasQuantumVulnerableAlgorithm": true` means RSA, DSA, ECDSA or EdDSA, which a quantum
computer could break – the signature keeps its value if a later document time-stamp with ML-DSA or SLH-DSA covers it
(`isProtectedByQuantumSafeTimestamp`). The JSON names are camelCase, as ASP.NET Core writes them. ML-DSA signatures can only be verified where the operating system supports
ML-DSA: Linux with OpenSSL 3.5 or later (check `openssl version` in the image) or Windows with post-quantum CNG.

Keep the password and the API key in a secret store in production. miPDFlib's resource limits (`PdfLimits`) protect
against decompression bombs and similar crafted files. For keys in an HSM or a cloud signing
service, replace `CertificateSigner` with your own `IExternalSigner`, most simply derived from `ExternalSigner`
(see [How to sign a PDF with PAdES in .NET](../../docs/howto/sign-pdf-pades-dotnet.md)).

## Limits

- Uploads are limited to 20 MB, invoices to 1,000 items.
- At most one document per processor is processed at a time; further requests wait up to 10 seconds, then get 503.
- A request gets an answer after 30 seconds at the latest (`Processing:TimeLimitSeconds`), 503 if the work is not done
  by then. Signing and validation cannot be cancelled, so the work goes on in the background; it keeps its slot until
  it has ended, so that documents built to take long cannot pile up.

For a service that processes documents from untrusted sources, run the work in a separate worker process with a time
and memory limit that can be ended, as [SECURITY.md](../../SECURITY.md) advises.
