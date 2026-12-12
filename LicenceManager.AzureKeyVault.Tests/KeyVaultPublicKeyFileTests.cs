using System;
using System.IO;
using System.Security.Cryptography;
using Xunit;

namespace LicenceManager.AzureKeyVault.Tests
{
    public class KeyVaultPublicKeyFileTests
    {
        private static string B64Url(byte[] b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        // Forme du JSON de « az keyvault key show » (partie publique uniquement).
        private static string Bundle(ECDsa ecdsa, string kty = "EC-HSM", string crv = "P-256", string exportable = "false",
            string enabled = "true", string keyOps = "[\"sign\", \"verify\"]")
        {
            ECParameters p = ecdsa.ExportParameters(false);
            return "{ \"attributes\": { \"enabled\": " + enabled + ", \"exportable\": " + exportable + " },"
                + " \"key\": { \"crv\": \"" + crv + "\", \"kid\": \"https://coffre-test.vault.azure.net/keys/cle/v1\","
                + " \"key_ops\": " + keyOps + ", \"kty\": \"" + kty + "\","
                + " \"x\": \"" + B64Url(p.Q.X) + "\", \"y\": \"" + B64Url(p.Q.Y) + "\" } }";
        }

        [Fact]
        public void Parse_AzCliBundle_GivesXThenYBase64()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.Equal(TestKeys.PublicBase64(ecdsa), KeyVaultPublicKeyFile.Parse(Bundle(ecdsa)).ToBase64());
        }

        [Fact]
        public void Parse_BareJwk_IsAccepted()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            ECParameters p = ecdsa.ExportParameters(false);
            string jwk = "{ \"kty\": \"EC\", \"crv\": \"P-256\", \"x\": \"" + B64Url(p.Q.X) + "\", \"y\": \"" + B64Url(p.Q.Y) + "\" }";
            Assert.Equal(TestKeys.PublicBase64(ecdsa), KeyVaultPublicKeyFile.Parse(jwk).ToBase64());
        }

        [Theory]
        [InlineData("EC", "P-384", "P-256")]
        [InlineData("RSA", "P-256", "EC P-256")]
        public void Parse_RefusesNonP256(string kty, string crv, string expected)
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var ex = Assert.Throws<ArgumentException>(() => KeyVaultPublicKeyFile.Parse(Bundle(ecdsa, kty, crv)));
            Assert.Contains(expected, ex.Message);
        }

        [Fact]
        public void Parse_RefusesExportableDisabledOrNoSign()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            Assert.Contains("non exportable", Assert.Throws<ArgumentException>(() => KeyVaultPublicKeyFile.Parse(Bundle(ecdsa, exportable: "true"))).Message);
            Assert.Contains("desactivee", Assert.Throws<ArgumentException>(() => KeyVaultPublicKeyFile.Parse(Bundle(ecdsa, enabled: "false"))).Message);
            Assert.Contains("sign", Assert.Throws<ArgumentException>(() => KeyVaultPublicKeyFile.Parse(Bundle(ecdsa, keyOps: "[\"verify\"]"))).Message);
        }

        [Fact]
        public void Parse_AcceptsCamelCaseKeyOpsAndPaddedBase64()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            ECParameters p = ecdsa.ExportParameters(false);
            string json = "{ \"key\": { \"kty\": \"EC\", \"crv\": \"P-256\", \"keyOps\": [\"sign\"],"
                + " \"x\": \"" + Convert.ToBase64String(p.Q.X) + "\", \"y\": \"" + Convert.ToBase64String(p.Q.Y) + "\" } }";
            Assert.Equal(TestKeys.PublicBase64(ecdsa), KeyVaultPublicKeyFile.Parse(json).ToBase64());
            Assert.Throws<ArgumentException>(() => KeyVaultPublicKeyFile.Parse(json.Replace("[\"sign\"]", "[\"verify\"]")));
        }

        [Fact]
        public void Parse_RefusesMalformedInput()
        {
            Assert.Throws<ArgumentNullException>(() => KeyVaultPublicKeyFile.Parse(null));
            Assert.Throws<ArgumentException>(() => KeyVaultPublicKeyFile.Parse("{ pas du json"));
            Assert.Throws<ArgumentException>(() => KeyVaultPublicKeyFile.Parse("[1, 2]"));
            Assert.Throws<ArgumentException>(() => KeyVaultPublicKeyFile.Parse("{ \"kty\": \"EC\", \"crv\": \"P-256\" }"));
            var ex = Assert.Throws<ArgumentException>(() =>
                KeyVaultPublicKeyFile.Parse("{ \"kty\": \"EC\", \"crv\": \"P-256\", \"x\": \"*\", \"y\": \"AAA\" }"));
            Assert.Contains("Base64url", ex.Message);
        }

        [Fact]
        public void Parse_RefusesPointOffCurve()
        {
            string jwk = "{ \"kty\": \"EC\", \"crv\": \"P-256\", \"x\": \"" + B64Url(new byte[32]) + "\", \"y\": \"" + B64Url(new byte[] { 1 }) + "\" }";
            Assert.Throws<ArgumentException>(() => KeyVaultPublicKeyFile.Parse(jwk));
        }

        [Fact]
        public void Run_PrintsPublicKeyAndFingerprint()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, Bundle(ecdsa));
                var output = new StringWriter();
                var error = new StringWriter();

                Assert.Equal(0, KeyVaultPublicKeyFile.Run(new[] { "--jwk", path }, output, error));
                Assert.Contains(TestKeys.PublicBase64(ecdsa), output.ToString());
                Assert.Contains("Empreinte : " + LicencePublicKey.FromBase64(TestKeys.PublicBase64(ecdsa)).Fingerprint, output.ToString());
                Assert.Equal(string.Empty, error.ToString());
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Run_ReportsUsageAndErrors()
        {
            var output = new StringWriter();
            var error = new StringWriter();
            Assert.Equal(2, KeyVaultPublicKeyFile.Run(Array.Empty<string>(), output, error));
            Assert.Equal(2, KeyVaultPublicKeyFile.Run(null, output, error));
            Assert.Contains("Usage", error.ToString());

            error = new StringWriter();
            string missing = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".json");
            Assert.Equal(1, KeyVaultPublicKeyFile.Run(new[] { "--jwk", missing }, output, error));
            Assert.StartsWith("Erreur", error.ToString());
            Assert.Equal(string.Empty, output.ToString());
        }
    }
}
