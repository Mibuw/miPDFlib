# miPDFlib web API sample

A minimal ASP.NET Core API that creates, signs and validates PDF documents with miPDFlib.

| Endpoint | Input | Output |
|---|---|---|
| `POST /invoices` | invoice as JSON | invoice PDF |
| `POST /sign` | PDF upload (`file`), optional `?reason=` | signed PDF (PAdES, with time-stamp if configured) |
| `POST /validate` | PDF upload (`file`) | signature report as JSON: integrity, trust of the certificate chain, changes after signing, level, algorithms and whether one is weak |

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

curl -X POST "http://localhost:8080/sign?reason=Approved" -F "file=@invoice.pdf" -o invoice-signed.pdf

curl -X POST http://localhost:8080/validate -F "file=@invoice-signed.pdf"
```

## Configuration

Without configuration the API signs with a self-signed demo certificate (logged as a warning). For real signatures
set the certificate and, for PAdES B-T, a time-stamp authority – as environment variables, for example:

```bash
docker run --rm -p 8080:8080 -v /path/to/certs:/certs:ro \
  -e Signing__PfxPath=/certs/signer.pfx -e Signing__PfxPassword=... \
  -e Signing__TimestampUrl=http://timestamp.digicert.com \
  mipdflib-webapi
```

`/validate` checks the certificate chains against the trust store of the machine (in the Docker image: the CA
certificates of the image), at the time of validation unless a time-stamp of a trusted authority proves an earlier
time. The demo certificate is not trusted, so its signatures are reported with `IsCertificateTrusted: false`. Nothing
is downloaded for the certificates of an uploaded document. `HasWeakAlgorithm: true` means that the signature or its
time-stamp uses SHA-1, MD5 or a key that is too short (RSA under 2,048 bits); `Errors` says which.

Keep the password in a secret store in production. Uploads are limited to 20 MB; miPDFlib's resource limits
(`PdfLimits`) protect against decompression bombs and similar crafted files. For keys in an HSM or a cloud signing
service, replace `CertificateSigner` with your own `IExternalSigner`
(see [How to sign a PDF with PAdES in .NET](../../docs/howto/sign-pdf-pades-dotnet.md)).
