using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Azure.Security.KeyVault.Keys;
using Azure.Security.KeyVault.Keys.Cryptography;
using Xunit;

namespace LicenceManager.AzureKeyVault.Tests
{
    public class KeyVaultLicenceSignerTests
    {
        // Identifiant de produit fictif, propre aux tests.
        private const int ProduitTest = 4242;
        private static readonly DateTime Today = new DateTime(2026, 12, 12, 12, 0, 0, DateTimeKind.Utc);

        private static LicenceData Sample() => new LicenceData
        {
            ProductId = ProduitTest,
            Client = "Client vente",
            Expiration = new DateTime(2027, 12, 31),
            Features = 0x5,
            Seats = 1,
        };

        [Theory]
        [InlineData(DSASignatureFormat.IeeeP1363FixedFieldConcatenation)]
        [InlineData(DSASignatureFormat.Rfc3279DerSequence)]
        public void IssuedKey_IsValidForExistingValidator(DSASignatureFormat format)
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var crypto = new FakeCryptographyClient(ecdsa) { Format = format };
            var signer = new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), crypto);

            string licence = new LicenceIssuer(signer).Issue(Sample());

            var validator = new LicenceValidator(TestKeys.PublicBase64(ecdsa));
            LicenceCheck check = validator.Validate(licence, ProduitTest, Today);
            Assert.Equal(LicenceStatus.Valid, check.Status);
            Assert.Equal("Client vente", check.Data.Client);
            Assert.Equal(1, crypto.Calls);
        }

        [Fact]
        public async Task IssueAsync_UsesAsyncSigning_AndKeyIsValid()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var crypto = new FakeCryptographyClient(ecdsa) { Format = DSASignatureFormat.Rfc3279DerSequence };
            var signer = new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), crypto);

            string licence = await new LicenceIssuer(signer).IssueAsync(Sample());

            Assert.True(new LicenceValidator(signer.PublicKey).Validate(licence, ProduitTest, Today).IsValid);
            Assert.Equal(1, crypto.Calls);
        }

        [Fact]
        public async Task SignAsync_HonoursCancellation()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signer = new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), new FakeCryptographyClient(ecdsa));
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            await Assert.ThrowsAsync<OperationCanceledException>(() => signer.SignAsync(new byte[] { 1 }, cts.Token));
        }

        [Fact]
        public void Sign_SendsSha256DigestWithEs256_AndReturns64Bytes()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var crypto = new FakeCryptographyClient(ecdsa) { Format = DSASignatureFormat.Rfc3279DerSequence };
            var signer = new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), crypto);
            byte[] payload = { 1, 2, 3, 4, 5 };

            byte[] signature = signer.Sign(payload);

            Assert.Equal(SignatureAlgorithm.ES256, crypto.LastAlgorithm);
            Assert.Equal(SHA256.HashData(payload), crypto.LastDigest);
            Assert.Equal(64, signature.Length);
            Assert.True(ecdsa.VerifyData(payload, signature, HashAlgorithmName.SHA256));
        }

        [Fact]
        public void Sign_NullPayload_Throws()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signer = new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), new FakeCryptographyClient(ecdsa));
            Assert.Throws<ArgumentNullException>(() => signer.Sign(null));
        }

        [Fact]
        public void PublicKey_IsXThenYInBase64()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signer = new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), new FakeCryptographyClient(ecdsa));

            Assert.Equal(TestKeys.PublicBase64(ecdsa), signer.PublicKey.ToBase64());
            Assert.Equal(88, signer.PublicKey.ToBase64().Length);
            Assert.Equal(TestKeys.PublicBase64(ecdsa), KeyVaultLicenceSigner.ReadPublicKey(TestKeys.Create(ecdsa)).ToBase64());
            Assert.Equal(new Uri("https://coffre-test.vault.azure.net/keys/cle-test/v1"), signer.KeyId);
        }

        [Fact]
        public void HsmKey_IsAccepted()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            KeyVaultKey key = TestKeys.Create(ecdsa, keyType: KeyType.EcHsm);
            Assert.Equal(TestKeys.PublicBase64(ecdsa), KeyVaultLicenceSigner.ReadPublicKey(key).ToBase64());
        }

        [Fact]
        public void KeyWithoutKeyOps_IsAccepted()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            KeyVaultKey key = TestKeys.Create(ecdsa, keyOps: Array.Empty<KeyOperation>());
            Assert.NotNull(KeyVaultLicenceSigner.ReadPublicKey(key));
        }

        [Fact]
        public void P384Key_IsRefused()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP384);
            var ex = Assert.Throws<ArgumentException>(() =>
                new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), new FakeCryptographyClient(ecdsa)));
            Assert.Contains("P-256", ex.Message);
        }

        [Fact]
        public void RsaKey_IsRefused()
        {
            using RSA rsa = RSA.Create(2048);
            var jwk = new JsonWebKey(rsa);
            KeyVaultKey key = KeyModelFactory.KeyVaultKey(new KeyProperties("cle-rsa"), jwk);
            var ex = Assert.Throws<ArgumentException>(() => KeyVaultLicenceSigner.ReadPublicKey(key));
            Assert.Contains("EC P-256", ex.Message);
        }

        [Fact]
        public void DisabledKey_IsRefused()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var ex = Assert.Throws<ArgumentException>(() => KeyVaultLicenceSigner.ReadPublicKey(TestKeys.Create(ecdsa, enabled: false)));
            Assert.Contains("desactivee", ex.Message);
        }

        [Fact]
        public void ExportableKey_IsRefused()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var ex = Assert.Throws<ArgumentException>(() => KeyVaultLicenceSigner.ReadPublicKey(TestKeys.Create(ecdsa, exportable: true)));
            Assert.Contains("non exportable", ex.Message);
        }

        [Fact]
        public void KeyWithoutSignOperation_IsRefused()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            KeyVaultKey key = TestKeys.Create(ecdsa, keyOps: new[] { KeyOperation.Verify });
            var ex = Assert.Throws<ArgumentException>(() => KeyVaultLicenceSigner.ReadPublicKey(key));
            Assert.Contains("sign", ex.Message);
        }

        [Fact]
        public void KeyWithoutJwk_OrNull_IsRefused()
        {
            Assert.Throws<ArgumentNullException>(() => KeyVaultLicenceSigner.ReadPublicKey(null));
            KeyVaultKey key = KeyModelFactory.KeyVaultKey(new KeyProperties("cle-vide"), null);
            Assert.Throws<ArgumentException>(() => KeyVaultLicenceSigner.ReadPublicKey(key));
        }

        [Fact]
        public void KeyWithoutCoordinates_IsRefused()
        {
            var ex = Assert.Throws<ArgumentException>(() => KeyVaultLicenceSigner.ReadPublicKey("EC", "P-256", null, new byte[32]));
            Assert.Contains("X et Y", ex.Message);
        }

        [Fact]
        public void NullCryptographyClient_IsRefused()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.Throws<ArgumentNullException>(() => new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), null));
        }

        [Fact]
        public void SignatureFromAnotherKey_IsRejectedByIssuer()
        {
            using ECDsa vaultKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            using ECDsa otherKey = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var signer = new KeyVaultLicenceSigner(TestKeys.Create(vaultKey), new FakeCryptographyClient(otherKey));

            Assert.Throws<CryptographicException>(() => new LicenceIssuer(signer).Issue(Sample()));
        }

        [Fact]
        public void UnexpectedAlgorithm_IsRejected()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var crypto = new FakeCryptographyClient(ecdsa) { ReturnedAlgorithm = SignatureAlgorithm.ES384 };
            var signer = new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), crypto);
            var ex = Assert.Throws<CryptographicException>(() => signer.Sign(new byte[] { 1 }));
            Assert.Contains("ES384", ex.Message);
        }

        [Fact]
        public async Task MissingSignature_IsRejected()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var crypto = new FakeCryptographyClient(ecdsa) { ReturnNullSignature = true };
            var signer = new KeyVaultLicenceSigner(TestKeys.Create(ecdsa), crypto);
            await Assert.ThrowsAsync<CryptographicException>(() => signer.SignAsync(new byte[] { 1 }));
        }

        [Fact]
        public async Task CreateAsync_ReadsKey_AndPinsItsVersion()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var crypto = new FakeCryptographyClient(ecdsa);
            var client = new FakeKeyClient(TestKeys.Create(ecdsa, version: "abc123"), crypto);

            KeyVaultLicenceSigner signer = await KeyVaultLicenceSigner.CreateAsync(client, "cle-test");

            Assert.Equal("cle-test", client.RequestedName);
            Assert.Null(client.RequestedVersion);
            Assert.Equal("cle-test", client.CryptoName);
            Assert.Equal("abc123", client.CryptoVersion);
            Assert.Equal(TestKeys.PublicBase64(ecdsa), signer.PublicKey.ToBase64());
            string licence = await new LicenceIssuer(signer).IssueAsync(Sample());
            Assert.True(new LicenceValidator(signer.PublicKey).Validate(licence, ProduitTest, Today).IsValid);
        }

        [Fact]
        public async Task CreateAsync_RefusesUnsuitableKey_BeforeCreatingCryptoClient()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var client = new FakeKeyClient(TestKeys.Create(ecdsa, exportable: true), new FakeCryptographyClient(ecdsa));

            await Assert.ThrowsAsync<ArgumentException>(() => KeyVaultLicenceSigner.CreateAsync(client, "cle-test", "v1"));
            Assert.Equal("v1", client.RequestedVersion);
            Assert.Null(client.CryptoName);
        }

        [Fact]
        public async Task CreateAsync_ValidatesArguments()
        {
            await Assert.ThrowsAsync<ArgumentNullException>(() => KeyVaultLicenceSigner.CreateAsync(null, "cle"));
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var client = new FakeKeyClient(TestKeys.Create(ecdsa), new FakeCryptographyClient(ecdsa));
            await Assert.ThrowsAsync<ArgumentException>(() => KeyVaultLicenceSigner.CreateAsync(client, " "));
        }
    }
}
