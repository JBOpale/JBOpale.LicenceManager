using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using LicenceManager;
using Xunit;

namespace LicenceManager.Tests
{
    public class LicenceSignerTests
    {
        // Identifiant de produit fictif, propre aux tests.
        private const int ProduitTest = 4242;
        private static readonly DateTime Today = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);

        private static LicenceData Sample() => new LicenceData { ProductId = ProduitTest, Client = "Essai", Expiration = new DateTime(2027, 1, 31) };

        // Signataire externe simule : signe avec une cle locale et rend la signature au format choisi.
        private sealed class ExternalSigner : IAsyncLicenceSigner
        {
            private readonly ILicenceSigner _inner;
            public ExternalSigner(LicenceSigningKey key, bool der, bool knowsPublicKey = true)
            {
                _inner = key;
                Der = der;
                PublicKey = knowsPublicKey ? key.PublicKey : null;
            }
            public bool Der { get; }
            public int SyncCalls, AsyncCalls;
            public LicencePublicKey PublicKey { get; }
            public byte[] Sign(byte[] payload)
            {
                SyncCalls++;
                byte[] p1363 = _inner.Sign(payload);
                return Der ? ToDer(p1363) : p1363;
            }
            public Task<byte[]> SignAsync(byte[] payload, CancellationToken cancellationToken = default)
            {
                AsyncCalls++;
                byte[] p1363 = _inner.Sign(payload);
                return Task.FromResult(Der ? ToDer(p1363) : p1363);
            }
        }

        private sealed class SyncOnlySigner : ILicenceSigner
        {
            private readonly Func<byte[], byte[]> _sign;
            public SyncOnlySigner(LicencePublicKey publicKey, Func<byte[], byte[]> sign)
            {
                PublicKey = publicKey;
                _sign = sign;
            }
            public LicencePublicKey PublicKey { get; }
            public byte[] Sign(byte[] payload) => _sign(payload);
        }

        // P1363 (r || s) -> DER SEQUENCE { INTEGER r, INTEGER s }, minimal (zeros de tete retires,
        // 0x00 ajoute si le bit de poids fort est a 1).
        internal static byte[] ToDer(byte[] p1363)
        {
            byte[] r = DerInteger(p1363, 0), s = DerInteger(p1363, 32);
            var der = new List<byte> { 0x30, (byte)(r.Length + s.Length) };
            der.AddRange(r);
            der.AddRange(s);
            return der.ToArray();
        }

        private static byte[] DerInteger(byte[] b, int offset)
        {
            int start = offset;
            while (start < offset + 31 && b[start] == 0) start++;
            var value = new List<byte>();
            if ((b[start] & 0x80) != 0) value.Add(0);
            for (int i = start; i < offset + 32; i++) value.Add(b[i]);
            var result = new List<byte> { 0x02, (byte)value.Count };
            result.AddRange(value);
            return result.ToArray();
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void ExternalSigner_IssuedKeyIsValid(bool der)
        {
            LicenceSigningKey key = LicenceSigningKey.Create();
            var signer = new ExternalSigner(key, der);
            var issuer = new LicenceIssuer(signer);

            string licence = issuer.Issue(Sample());

            Assert.Equal(1, signer.SyncCalls);
            Assert.Same(key.PublicKey, issuer.PublicKey);
            LicenceCheck check = new LicenceValidator(key.PublicKey.ToBase64()).Validate(licence, ProduitTest, Today);
            Assert.Equal(LicenceStatus.Valid, check.Status);
            Assert.Equal("Essai", check.Data.Client);
        }

        [Fact]
        public async Task IssueAsync_UsesAsyncSigner()
        {
            LicenceSigningKey key = LicenceSigningKey.Create();
            var signer = new ExternalSigner(key, der: true);

            string licence = await new LicenceIssuer(signer).IssueAsync(Sample());

            Assert.Equal(1, signer.AsyncCalls);
            Assert.Equal(0, signer.SyncCalls);
            Assert.True(new LicenceValidator(key.PublicKey).Validate(licence, ProduitTest, Today).IsValid);
        }

        [Fact]
        public async Task IssueAsync_FallsBackToSyncSigner()
        {
            LicenceSigningKey key = LicenceSigningKey.Create();
            var data = Sample();

            string licence = await new LicenceIssuer(key).IssueAsync(data);

            Assert.NotEqual(0UL, data.LicenceId);
            Assert.True(new LicenceValidator(key.PublicKey).Validate(licence, ProduitTest, Today).IsValid);
        }

        [Fact]
        public void SameKey_SameData_ExternalAndLocalSignersGiveEquivalentKeys()
        {
            LicenceSigningKey key = LicenceSigningKey.Create();
            var data = Sample();
            data.LicenceId = 42;
            string local = new LicenceIssuer(key).Issue(data);
            string external = new LicenceIssuer(new ExternalSigner(key, der: true)).Issue(data);

            var validator = new LicenceValidator(key.PublicKey);
            Assert.Equal(42UL, validator.Validate(local, ProduitTest, Today).Data.LicenceId);
            Assert.Equal(42UL, validator.Validate(external, ProduitTest, Today).Data.LicenceId);
            // ECDSA est aleatoire : seules les 64 octets de signature different, la longueur est identique.
            Assert.Equal(local.Length, external.Length);
        }

        [Fact]
        public void SignerWithoutPublicKey_IsNotVerifiedByIssuer()
        {
            LicenceSigningKey key = LicenceSigningKey.Create();
            var issuer = new LicenceIssuer(new ExternalSigner(key, der: false, knowsPublicKey: false));

            Assert.Null(issuer.PublicKey);
            Assert.True(new LicenceValidator(key.PublicKey).Validate(issuer.Issue(Sample()), ProduitTest, Today).IsValid);
        }

        [Fact]
        public void SignatureOfAnotherKey_IsRejected()
        {
            LicenceSigningKey announced = LicenceSigningKey.Create();
            ILicenceSigner actual = LicenceSigningKey.Create();
            var issuer = new LicenceIssuer(new SyncOnlySigner(announced.PublicKey, actual.Sign));

            var ex = Assert.Throws<CryptographicException>(() => issuer.Issue(Sample()));
            Assert.Contains("cle publique", ex.Message);
        }

        [Fact]
        public void MissingOrMalformedSignature_IsRejected()
        {
            LicenceSigningKey key = LicenceSigningKey.Create();
            Assert.Throws<CryptographicException>(() => new LicenceIssuer(new SyncOnlySigner(key.PublicKey, _ => null)).Issue(Sample()));
            Assert.Throws<CryptographicException>(() => new LicenceIssuer(new SyncOnlySigner(key.PublicKey, _ => new byte[10])).Issue(Sample()));
        }

        [Fact]
        public void Constructors_RejectNull()
        {
            Assert.Equal("key", Assert.Throws<ArgumentNullException>(() => new LicenceIssuer((LicenceSigningKey)null)).ParamName);
            Assert.Equal("signer", Assert.Throws<ArgumentNullException>(() => new LicenceIssuer((ILicenceSigner)null)).ParamName);
            Assert.Throws<ArgumentNullException>(() => new LicenceIssuer(LicenceSigningKey.Create()).Issue(null));
        }

        [Fact]
        public void SigningKey_AsSigner_Returns64BytesP1363_AndRejectsNull()
        {
            LicenceSigningKey key = LicenceSigningKey.Create();
            ILicenceSigner signer = key;
            byte[] payload = { 1, 2, 3 };

            byte[] signature = signer.Sign(payload);

            Assert.Equal(64, signature.Length);
            Assert.True(key.PublicKey.Verify(payload, signature));
            Assert.Same(key.PublicKey, signer.PublicKey);
            Assert.Throws<ArgumentNullException>(() => signer.Sign(null));
        }

        // --- EcdsaSignatureFormat --------------------------------------------------------------

        [Fact]
        public void ToP1363_KeepsP1363_AsCopy()
        {
            byte[] p1363 = new byte[64];
            p1363[0] = 0x30;
            byte[] result = EcdsaSignatureFormat.ToP1363(p1363);
            Assert.Equal(p1363, result);
            Assert.NotSame(p1363, result);
        }

        [Fact]
        public void ToP1363_ConvertsDer_WithSignByteAndShortValues()
        {
            byte[] p1363 = new byte[64];
            p1363[0] = 0x80;              // r : bit de poids fort -> 0x00 de signe en DER
            p1363[31] = 0x01;
            p1363[63] = 0x05;             // s : 1 seul octet significatif
            byte[] der = ToDer(p1363);
            Assert.Equal(0x21, der[3]);   // r sur 33 octets
            Assert.Equal(EcdsaSignatureFormat.P1363Size, EcdsaSignatureFormat.ToP1363(der).Length);
            Assert.Equal(p1363, EcdsaSignatureFormat.ToP1363(der));
        }

        [Fact]
        public void ToP1363_ConvertsRealDerSignature()
        {
            LicenceSigningKey key = LicenceSigningKey.Create();
            byte[] payload = { 9, 8, 7 };
            byte[] p1363 = ((ILicenceSigner)key).Sign(payload);
            Assert.Equal(p1363, EcdsaSignatureFormat.ToP1363(ToDer(p1363)));
        }

        public static IEnumerable<object[]> InvalidDer()
        {
            yield return new object[] { new byte[] { } };                                   // vide
            yield return new object[] { new byte[] { 0x31, 0x06, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01 } }; // pas une SEQUENCE
            yield return new object[] { new byte[] { 0x30, 0x07, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01 } }; // longueur de SEQUENCE fausse
            yield return new object[] { new byte[] { 0x30, 0x06, 0x03, 0x01, 0x01, 0x02, 0x01, 0x01 } }; // pas un INTEGER
            yield return new object[] { new byte[] { 0x30, 0x06, 0x02, 0x00, 0x01, 0x02, 0x01, 0x01 } }; // INTEGER vide
            yield return new object[] { new byte[] { 0x30, 0x06, 0x02, 0x05, 0x01, 0x02, 0x01, 0x01 } }; // INTEGER deborde
            yield return new object[] { new byte[] { 0x30, 0x06, 0x02, 0x01, 0x81, 0x02, 0x01, 0x01 } }; // negatif
            yield return new object[] { new byte[] { 0x30, 0x03, 0x02, 0x01, 0x01 } };                   // s absent
            yield return new object[] { new byte[] { 0x30, 0x09, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01, 0x05, 0x01, 0x00 } }; // donnees en trop
            yield return new object[] { new byte[] { 0x30, 0x82, 0x00, 0x06, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01 } };       // forme longue
            yield return new object[] { new byte[] { 0x30, 0x81, 0x06, 0x02, 0x01, 0x01, 0x02, 0x01, 0x01 } };             // forme longue
            yield return new object[] { new byte[] { 0x30 } };                                                             // tronquee
            var tooLong = new List<byte> { 0x30, 0x26, 0x02, 0x21 };                                   // r de 33 octets significatifs
            tooLong.Add(0x01);
            tooLong.AddRange(new byte[32]);
            tooLong.AddRange(new byte[] { 0x02, 0x01, 0x01 });
            yield return new object[] { tooLong.ToArray() };
        }

        [Theory]
        [MemberData(nameof(InvalidDer))]
        public void ToP1363_RejectsInvalidDer(byte[] der)
        {
            Assert.Throws<CryptographicException>(() => EcdsaSignatureFormat.ToP1363(der));
        }

        [Fact]
        public void ToP1363_RejectsNull()
        {
            Assert.Throws<ArgumentNullException>(() => EcdsaSignatureFormat.ToP1363(null));
        }

        // --- LicencePublicKey.FromCoordinates -----------------------------------------------------

        [Fact]
        public void FromCoordinates_MatchesBase64Export()
        {
            LicenceSigningKey key = LicenceSigningKey.Create();
            byte[] xy = Convert.FromBase64String(key.PublicKey.ToBase64());
            byte[] x = new byte[32], y = new byte[32];
            Buffer.BlockCopy(xy, 0, x, 0, 32);
            Buffer.BlockCopy(xy, 32, y, 0, 32);

            Assert.Equal(key.PublicKey.ToBase64(), LicencePublicKey.FromCoordinates(x, y).ToBase64());
        }

        [Fact]
        public void FromCoordinates_PadsShortCoordinates()
        {
            // Generateur de P-256 : X sans zero de tete, mais on teste le cadrage avec une copie tronquee
            // d'un point dont X commence par un zero.
            for (int attempt = 0; attempt < 2000; attempt++)
            {
                LicenceSigningKey key = LicenceSigningKey.Create();
                byte[] xy = Convert.FromBase64String(key.PublicKey.ToBase64());
                if (xy[0] != 0) continue;
                byte[] x = new byte[31], y = new byte[32];
                Buffer.BlockCopy(xy, 1, x, 0, 31);
                Buffer.BlockCopy(xy, 32, y, 0, 32);
                Assert.Equal(key.PublicKey.ToBase64(), LicencePublicKey.FromCoordinates(x, y).ToBase64());
                return;
            }
            Assert.Fail("Aucune cle avec X commencant par 0 en 2000 essais (probabilite ~4e-4).");
        }

        [Fact]
        public void FromCoordinates_RejectsInvalidInput()
        {
            Assert.Equal("x", Assert.Throws<ArgumentException>(() => LicencePublicKey.FromCoordinates(null, new byte[32])).ParamName);
            Assert.Equal("y", Assert.Throws<ArgumentException>(() => LicencePublicKey.FromCoordinates(new byte[32], new byte[0])).ParamName);
            Assert.Throws<ArgumentException>(() => LicencePublicKey.FromCoordinates(new byte[33], new byte[32]));
            Assert.Throws<ArgumentException>(() => LicencePublicKey.FromCoordinates(new byte[32], new byte[] { 1 })); // hors courbe
        }
    }
}
