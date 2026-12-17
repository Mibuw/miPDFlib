using System.Formats.Asn1;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace MiPdf.Signatures;

/// <summary>
/// Verifies RSASSA-PSS and ECDSA signatures in managed code, for platforms whose cryptography lacks them: Mono has
/// neither ECDSA nor RSASSA-PSS. Only public keys and public data are involved, so the time a check takes reveals
/// nothing secret. Compiled for every target, so that the tests compare it with the implementations of .NET.
/// </summary>
internal static class ManagedSignatures
{
    /// <summary>
    /// Verifies an RSASSA-PSS signature of <paramref name="hash"/> (RFC 8017, 8.1.2) with MGF1 of the same hash and a
    /// salt as long as the hash, as <see cref="RSASignaturePadding.Pss"/> does.
    /// </summary>
    public static bool VerifyRsaPss(ReadOnlySpan<byte> modulus, ReadOnlySpan<byte> exponent, ReadOnlySpan<byte> hash,
        HashAlgorithmName hashAlgorithm, ReadOnlySpan<byte> signature)
    {
        int hLen = HashLength(hashAlgorithm);
        var n = FromBigEndian(modulus);
        var e = FromBigEndian(exponent);
        if (hash.Length != hLen || n.Sign <= 0 || n.IsEven || e.Sign <= 0) return false;
        int modBits = BitLength(n);
        if (signature.Length != (modBits + 7) / 8) return false;
        var s = FromBigEndian(signature);
        if (s >= n) return false;
        // EMSA-PSS-VERIFY (9.1.2) with emBits = modBits - 1
        int emBits = modBits - 1, emLen = (emBits + 7) / 8, sLen = hLen;
        if (!TryToBigEndian(BigInteger.ModPow(s, e, n), emLen, out var em)) return false;
        if (emLen < hLen + sLen + 2 || em[emLen - 1] != 0xBC) return false;
        int dbLen = emLen - hLen - 1;
        byte allowed = (byte)(0xFF >> (8 * emLen - emBits));
        if ((em[0] & ~allowed) != 0) return false;
        var h = em.AsSpan(dbLen, hLen);
        var db = Mgf1(h, dbLen, hashAlgorithm);
        for (int i = 0; i < dbLen; i++) db[i] ^= em[i];
        db[0] &= allowed;
        int psLen = dbLen - sLen - 1;
        for (int i = 0; i < psLen; i++)
            if (db[i] != 0) return false;
        if (db[psLen] != 0x01) return false;
        var mPrime = new byte[8 + hLen + sLen];
        hash.CopyTo(mPrime.AsSpan(8));
        db.AsSpan(dbLen - sLen).CopyTo(mPrime.AsSpan(8 + hLen));
        return CmsBuilder.Hash(hashAlgorithm, mPrime).AsSpan().SequenceEqual(h);
    }

    /// <summary>The modulus and the public exponent of an RSA key (RSAPublicKey, RFC 8017, A.1.1); null if unreadable.</summary>
    public static (byte[] Modulus, byte[] Exponent)? RsaPublicKey(ReadOnlyMemory<byte> rsaPublicKey)
    {
        try
        {
            var reader = new AsnReader(rsaPublicKey, AsnEncodingRules.DER);
            var sequence = reader.ReadSequence();
            var modulus = sequence.ReadIntegerBytes();
            var exponent = sequence.ReadIntegerBytes();
            if (sequence.HasData || reader.HasData || modulus.Span[0] >= 0x80 || exponent.Span[0] >= 0x80) return null;
            return (TrimZeros(modulus.Span).ToArray(), TrimZeros(exponent.Span).ToArray());
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    /// <summary>
    /// Verifies an ECDSA signature of <paramref name="hash"/> (SEC 1, 4.1.4) in IEEE P1363 form (r || s) with the public
    /// key <paramref name="point"/> (uncompressed, SEC 1, 2.3.3) on the named curve <paramref name="curveOid"/>; null
    /// if the curve is none of P-256, P-384, P-521, brainpoolP256r1, brainpoolP384r1 and brainpoolP512r1.
    /// </summary>
    public static bool? VerifyEcdsa(string curveOid, ReadOnlySpan<byte> point, ReadOnlySpan<byte> hash, ReadOnlySpan<byte> signature)
    {
        if (Curve.Get(curveOid) is not { } curve) return null;
        if (!curve.TryDecode(point, out var q)) return false;
        int size = curve.FieldBytes;
        if (signature.Length != 2 * size) return false;
        var r = FromBigEndian(signature.Slice(0, size));
        var s = FromBigEndian(signature.Slice(size));
        var order = curve.Order;
        if (r.Sign <= 0 || r >= order || s.Sign <= 0 || s >= order) return false;
        // the leftmost bits of the hash, as many as the order has
        var e = FromBigEndian(hash);
        int excess = 8 * hash.Length - curve.OrderBits;
        if (excess > 0) e >>= excess;
        var w = BigInteger.ModPow(s, order - 2, order);
        var u1 = e * w % order;
        var u2 = r * w % order;
        var sum = curve.SumOfProducts(u1, u2, q);
        if (sum.IsInfinity) return false;
        return curve.AffineX(sum) % order == r;
    }

    /// <summary>
    /// The size in bits of an EC key: of its named curve, if it is one of those of <see cref="VerifyEcdsa"/>; null for
    /// other curves and explicit parameters.
    /// </summary>
    public static int? EcKeySize(string? curveOid) => curveOid != null && Curve.Get(curveOid) is { } curve ? curve.FieldBits : null;

    /// <summary>The OID of the named curve of an EC public key (ECParameters, RFC 5480, 2.1.1); null for explicit parameters.</summary>
    public static string? NamedCurve(X509Certificate2 certificate)
    {
        try
        {
            if (certificate.PublicKey.EncodedParameters?.RawData is not { } parameters) return null;
            var reader = new AsnReader(parameters, AsnEncodingRules.DER);
            if (!reader.PeekTag().HasSameClassAndValue(Asn1Tag.ObjectIdentifier)) return null;
            string oid = reader.ReadObjectIdentifier();
            return reader.HasData ? null : oid;
        }
        catch (AsnContentException)
        {
            return null;
        }
    }

    /// <summary>
    /// An ECDSA signature in DER (SEQUENCE of r and s, RFC 3279) in IEEE P1363 form, each value in
    /// <paramref name="fieldBytes"/> bytes; empty if it is no such sequence or a value does not fit, as the conversion of
    /// .NET has it.
    /// </summary>
    public static byte[] DerToP1363(ReadOnlySpan<byte> der, int fieldBytes)
    {
        try
        {
            var reader = new AsnReader(der.ToArray(), AsnEncodingRules.DER);
            var sequence = reader.ReadSequence();
            var r = sequence.ReadIntegerBytes().Span;
            var s = sequence.ReadIntegerBytes().Span;
            if (sequence.HasData || reader.HasData) return [];
            var result = new byte[2 * fieldBytes];
            if (!CopyField(r, result.AsSpan(0, fieldBytes)) || !CopyField(s, result.AsSpan(fieldBytes, fieldBytes))) return [];
            return result;
        }
        catch (AsnContentException)
        {
            return [];
        }

        static bool CopyField(ReadOnlySpan<byte> integer, Span<byte> target)
        {
            integer = TrimZeros(integer);
            if (integer.Length > target.Length) return false;
            integer.CopyTo(target.Slice(target.Length - integer.Length));
            return true;
        }
    }

    private static ReadOnlySpan<byte> TrimZeros(ReadOnlySpan<byte> value)
    {
        while (value.Length > 0 && value[0] == 0) value = value.Slice(1);
        return value;
    }

    private static int HashLength(HashAlgorithmName name) => name.Name switch
    {
        "SHA1" => 20,
        "SHA256" => 32,
        "SHA384" => 48,
        "SHA512" => 64,
        _ => throw new CryptographicException($"Unsupported digest algorithm {name.Name}."),
    };

    /// <summary>MGF1 (RFC 8017, B.2.1) with the hash <paramref name="hashAlgorithm"/>.</summary>
    private static byte[] Mgf1(ReadOnlySpan<byte> seed, int length, HashAlgorithmName hashAlgorithm)
    {
        var mask = new byte[length];
        var input = new byte[seed.Length + 4];
        seed.CopyTo(input);
        for (int offset = 0, counter = 0; offset < length; counter++)
        {
            input[seed.Length] = (byte)(counter >> 24);
            input[seed.Length + 1] = (byte)(counter >> 16);
            input[seed.Length + 2] = (byte)(counter >> 8);
            input[seed.Length + 3] = (byte)counter;
            var block = CmsBuilder.Hash(hashAlgorithm, input);
            int count = Math.Min(block.Length, length - offset);
            block.AsSpan(0, count).CopyTo(mask.AsSpan(offset));
            offset += count;
        }
        return mask;
    }

    /// <summary>A non-negative integer from big-endian bytes.</summary>
    internal static BigInteger FromBigEndian(ReadOnlySpan<byte> bytes)
    {
        var little = new byte[bytes.Length + 1];
        for (int i = 0; i < bytes.Length; i++) little[i] = bytes[bytes.Length - 1 - i];
        return new BigInteger(little);
    }

    /// <summary>A non-negative integer as big-endian bytes of the given length; false if it does not fit.</summary>
    internal static bool TryToBigEndian(BigInteger value, int length, out byte[] bytes)
    {
        bytes = new byte[length];
        var little = value.ToByteArray();
        int count = little.Length;
        while (count > 0 && little[count - 1] == 0) count--;
        if (count > length) return false;
        for (int i = 0; i < count; i++) bytes[length - 1 - i] = little[i];
        return true;
    }

    internal static int BitLength(BigInteger value)
    {
        var little = value.ToByteArray();
        int top = little.Length - 1;
        while (top > 0 && little[top] == 0) top--;
        int bits = 8 * top;
        for (int b = little[top]; b != 0; b >>= 1) bits++;
        return bits;
    }

    /// <summary>A point in Jacobian coordinates (x = X/Z², y = Y/Z³); Z = 0 is the point at infinity.</summary>
    private readonly record struct Point(BigInteger X, BigInteger Y, BigInteger Z)
    {
        public bool IsInfinity => Z.IsZero;
    }

    /// <summary>A curve y² = x³ + ax + b over the prime field of p with a base point of prime order and cofactor 1.</summary>
    private sealed class Curve
    {
        private readonly BigInteger _p, _a, _b;
        private readonly Point _g;

        private Curve(string p, string a, string b, string gx, string gy, string n)
        {
            _p = Hex(p);
            _a = Hex(a);
            _b = Hex(b);
            _g = new Point(Hex(gx), Hex(gy), BigInteger.One);
            Order = Hex(n);
            FieldBits = BitLength(_p);
            FieldBytes = (FieldBits + 7) / 8;
            OrderBits = BitLength(Order);
        }

        public BigInteger Order { get; }
        public int FieldBits { get; }
        public int FieldBytes { get; }
        public int OrderBits { get; }

        private static BigInteger Hex(string hex)
        {
            var bytes = new byte[hex.Length / 2];
            for (int i = 0; i < bytes.Length; i++) bytes[i] = Convert.ToByte(hex.Substring(2 * i, 2), 16);
            return FromBigEndian(bytes);
        }

        // the parameters as .NET exports them (ECDsa.ExportExplicitParameters); the tests compare them
        private static readonly Dictionary<string, Curve> Curves = new()
        {
            ["1.2.840.10045.3.1.7"] = new( // P-256
                "FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFF",
                "FFFFFFFF00000001000000000000000000000000FFFFFFFFFFFFFFFFFFFFFFFC",
                "5AC635D8AA3A93E7B3EBBD55769886BC651D06B0CC53B0F63BCE3C3E27D2604B",
                "6B17D1F2E12C4247F8BCE6E563A440F277037D812DEB33A0F4A13945D898C296",
                "4FE342E2FE1A7F9B8EE7EB4A7C0F9E162BCE33576B315ECECBB6406837BF51F5",
                "FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551"),
            ["1.3.132.0.34"] = new( // P-384
                "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEFFFFFFFF0000000000000000FFFFFFFF",
                "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFEFFFFFFFF0000000000000000FFFFFFFC",
                "B3312FA7E23EE7E4988E056BE3F82D19181D9C6EFE8141120314088F5013875AC656398D8A2ED19D2A85C8EDD3EC2AEF",
                "AA87CA22BE8B05378EB1C71EF320AD746E1D3B628BA79B9859F741E082542A385502F25DBF55296C3A545E3872760AB7",
                "3617DE4A96262C6F5D9E98BF9292DC29F8F41DBD289A147CE9DA3113B5F0B8C00A60B1CE1D7E819D7A431D7C90EA0E5F",
                "FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC7634D81F4372DDF581A0DB248B0A77AECEC196ACCC52973"),
            ["1.3.132.0.35"] = new( // P-521
                "01FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFF",
                "01FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFC",
                "0051953EB9618E1C9A1F929A21A0B68540EEA2DA725B99B315F3B8B489918EF109E156193951EC7E937B1652C0BD3BB1BF073573DF883D2C34F1EF451FD46B503F00",
                "00C6858E06B70404E9CD9E3ECB662395B4429C648139053FB521F828AF606B4D3DBAA14B5E77EFE75928FE1DC127A2FFA8DE3348B3C1856A429BF97E7E31C2E5BD66",
                "011839296A789A3BC0045C8A5FB42C7D1BD998F54449579B446817AFBD17273E662C97EE72995EF42640C550B9013FAD0761353C7086A272C24088BE94769FD16650",
                "01FFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFFA51868783BF2F966B7FCC0148F709A5D03BB5C9B8899C47AEBB6FB71E91386409"),
            ["1.3.36.3.3.2.8.1.1.7"] = new( // brainpoolP256r1
                "A9FB57DBA1EEA9BC3E660A909D838D726E3BF623D52620282013481D1F6E5377",
                "7D5A0975FC2C3057EEF67530417AFFE7FB8055C126DC5C6CE94A4B44F330B5D9",
                "26DC5C6CE94A4B44F330B5D9BBD77CBF958416295CF7E1CE6BCCDC18FF8C07B6",
                "8BD2AEB9CB7E57CB2C4B482FFC81B7AFB9DE27E1E3BD23C23A4453BD9ACE3262",
                "547EF835C3DAC4FD97F8461A14611DC9C27745132DED8E545C1D54C72F046997",
                "A9FB57DBA1EEA9BC3E660A909D838D718C397AA3B561A6F7901E0E82974856A7"),
            ["1.3.36.3.3.2.8.1.1.11"] = new( // brainpoolP384r1
                "8CB91E82A3386D280F5D6F7E50E641DF152F7109ED5456B412B1DA197FB71123ACD3A729901D1A71874700133107EC53",
                "7BC382C63D8C150C3C72080ACE05AFA0C2BEA28E4FB22787139165EFBA91F90F8AA5814A503AD4EB04A8C7DD22CE2826",
                "04A8C7DD22CE28268B39B55416F0447C2FB77DE107DCD2A62E880EA53EEB62D57CB4390295DBC9943AB78696FA504C11",
                "1D1C64F068CF45FFA2A63A81B7C13F6B8847A3E77EF14FE3DB7FCAFE0CBD10E8E826E03436D646AAEF87B2E247D4AF1E",
                "8ABE1D7520F9C2A45CB1EB8E95CFD55262B70B29FEEC5864E19C054FF99129280E4646217791811142820341263C5315",
                "8CB91E82A3386D280F5D6F7E50E641DF152F7109ED5456B31F166E6CAC0425A7CF3AB6AF6B7FC3103B883202E9046565"),
            ["1.3.36.3.3.2.8.1.1.13"] = new( // brainpoolP512r1
                "AADD9DB8DBE9C48B3FD4E6AE33C9FC07CB308DB3B3C9D20ED6639CCA703308717D4D9B009BC66842AECDA12AE6A380E62881FF2F2D82C68528AA6056583A48F3",
                "7830A3318B603B89E2327145AC234CC594CBDD8D3DF91610A83441CAEA9863BC2DED5D5AA8253AA10A2EF1C98B9AC8B57F1117A72BF2C7B9E7C1AC4D77FC94CA",
                "3DF91610A83441CAEA9863BC2DED5D5AA8253AA10A2EF1C98B9AC8B57F1117A72BF2C7B9E7C1AC4D77FC94CADC083E67984050B75EBAE5DD2809BD638016F723",
                "81AEE4BDD82ED9645A21322E9C4C6A9385ED9F70B5D916C1B43B62EEF4D0098EFF3B1F78E2D0D48D50D1687B93B97D5F7C6D5047406A5E688B352209BCB9F822",
                "7DDE385D566332ECC0EABFA9CF7822FDF209F70024A57B1AA000C55B881F8111B2DCDE494A5F485E5BCA4BD88A2763AED1CA2B2FA8F0540678CD1E0F3AD80892",
                "AADD9DB8DBE9C48B3FD4E6AE33C9FC07CB308DB3B3C9D20ED6639CCA70330870553E5C414CA92619418661197FAC10471DB1D381085DDADDB58796829CA90069"),
        };

        public static Curve? Get(string oid) => Curves.TryGetValue(oid, out var curve) ? curve : null;

        /// <summary>The parameters (p, a, b, x and y of the base point, order) as big-endian bytes, for the tests.</summary>
        internal static (byte[] P, byte[] A, byte[] B, byte[] Gx, byte[] Gy, byte[] N)? Parameters(string oid)
        {
            if (Get(oid) is not { } c) return null;
            byte[] Bytes(BigInteger v, int length) => TryToBigEndian(v, length, out var b) ? b : throw new InvalidOperationException();
            int size = c.FieldBytes;
            return (Bytes(c._p, size), Bytes(c._a, size), Bytes(c._b, size), Bytes(c._g.X, size), Bytes(c._g.Y, size), Bytes(c.Order, (c.OrderBits + 7) / 8));
        }

        /// <summary>
        /// Decodes an uncompressed point (0x04, x, y); false if it is another form, a coordinate is not below p or the
        /// point is not on the curve.
        /// </summary>
        public bool TryDecode(ReadOnlySpan<byte> encoded, out Point point)
        {
            point = default;
            if (encoded.Length != 1 + 2 * FieldBytes || encoded[0] != 0x04) return false;
            var x = FromBigEndian(encoded.Slice(1, FieldBytes));
            var y = FromBigEndian(encoded.Slice(1 + FieldBytes));
            if (x >= _p || y >= _p) return false;
            if (Mod(y * y - (x * x * x + _a * x + _b)) != 0) return false;
            point = new Point(x, y, BigInteger.One);
            return true;
        }

        public BigInteger AffineX(Point point)
        {
            var zInverse = BigInteger.ModPow(point.Z, _p - 2, _p);
            return Mod(point.X * zInverse * zInverse);
        }

        /// <summary>u1·G + u2·Q (Shamir's trick: one pass over the bits of both scalars).</summary>
        public Point SumOfProducts(BigInteger u1, BigInteger u2, Point q)
        {
            var both = Add(_g, q);
            var result = new Point(BigInteger.One, BigInteger.One, BigInteger.Zero);
            for (int bit = Math.Max(BitLength(u1), BitLength(u2)) - 1; bit >= 0; bit--)
            {
                result = Double(result);
                bool a = !(u1 >> bit).IsEven, b = !(u2 >> bit).IsEven;
                if (a && b) result = Add(result, both);
                else if (a) result = Add(result, _g);
                else if (b) result = Add(result, q);
            }
            return result;
        }

        private BigInteger Mod(BigInteger value)
        {
            var r = BigInteger.Remainder(value, _p);
            return r.Sign < 0 ? r + _p : r;
        }

        private Point Double(Point p)
        {
            if (p.IsInfinity || p.Y.IsZero) return new Point(BigInteger.One, BigInteger.One, BigInteger.Zero);
            var yy = Mod(p.Y * p.Y);
            var s = Mod(4 * p.X * yy);
            var zz = Mod(p.Z * p.Z);
            var m = Mod(3 * p.X * p.X + _a * zz * zz);
            var x = Mod(m * m - 2 * s);
            var y = Mod(m * (s - x) - 8 * yy * yy);
            var z = Mod(2 * p.Y * p.Z);
            return new Point(x, y, z);
        }

        private Point Add(Point p, Point q)
        {
            if (p.IsInfinity) return q;
            if (q.IsInfinity) return p;
            var pz2 = Mod(p.Z * p.Z);
            var qz2 = Mod(q.Z * q.Z);
            var u1 = Mod(p.X * qz2);
            var u2 = Mod(q.X * pz2);
            var s1 = Mod(p.Y * qz2 * q.Z);
            var s2 = Mod(q.Y * pz2 * p.Z);
            if (u1 == u2) return s1 == s2 ? Double(p) : new Point(BigInteger.One, BigInteger.One, BigInteger.Zero);
            var h = Mod(u2 - u1);
            var r = Mod(s2 - s1);
            var hh = Mod(h * h);
            var hhh = Mod(hh * h);
            var v = Mod(u1 * hh);
            var x = Mod(r * r - hhh - 2 * v);
            var y = Mod(r * (v - x) - s1 * hhh);
            var z = Mod(h * p.Z * q.Z);
            return new Point(x, y, z);
        }
    }

    /// <summary>The curve parameters, for the tests that compare them with those of .NET.</summary>
    internal static (byte[] P, byte[] A, byte[] B, byte[] Gx, byte[] Gy, byte[] N)? CurveParameters(string oid) => Curve.Parameters(oid);
}
