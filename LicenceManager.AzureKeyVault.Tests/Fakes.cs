using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Azure;
using Azure.Security.KeyVault.Keys;
using Azure.Security.KeyVault.Keys.Cryptography;

namespace LicenceManager.AzureKeyVault.Tests
{
    // Faux client de signature : signe localement avec une cle ECDsa, comme le ferait Key Vault
    // (ES256 sur le condense fourni). Aucun reseau.
    internal sealed class FakeCryptographyClient : CryptographyClient
    {
        private readonly ECDsa _key;

        public FakeCryptographyClient(ECDsa key) => _key = key;

        public DSASignatureFormat Format { get; set; } = DSASignatureFormat.IeeeP1363FixedFieldConcatenation;
        public SignatureAlgorithm ReturnedAlgorithm { get; set; } = SignatureAlgorithm.ES256;
        public bool ReturnNullSignature { get; set; }
        public int Calls { get; private set; }
        public SignatureAlgorithm LastAlgorithm { get; private set; }
        public byte[] LastDigest { get; private set; }

        public override SignResult Sign(SignatureAlgorithm algorithm, byte[] digest, CancellationToken cancellationToken = default)
        {
            Calls++;
            LastAlgorithm = algorithm;
            LastDigest = digest;
            byte[] signature = ReturnNullSignature ? null : _key.SignHash(digest, Format);
            return CryptographyModelFactory.SignResult("https://coffre-test.vault.azure.net/keys/test/v1", signature, ReturnedAlgorithm);
        }

        public override Task<SignResult> SignAsync(SignatureAlgorithm algorithm, byte[] digest, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(Sign(algorithm, digest, cancellationToken));
        }
    }

    // Faux client de coffre : rend une cle et un client de signature, en notant la version demandee.
    internal sealed class FakeKeyClient : KeyClient
    {
        private readonly KeyVaultKey _key;
        private readonly CryptographyClient _crypto;

        public FakeKeyClient(KeyVaultKey key, CryptographyClient crypto)
        {
            _key = key;
            _crypto = crypto;
        }

        public string RequestedName { get; private set; }
        public string RequestedVersion { get; private set; }
        public string CryptoName { get; private set; }
        public string CryptoVersion { get; private set; }

        public override Task<Response<KeyVaultKey>> GetKeyAsync(string name, string version = null, CancellationToken cancellationToken = default)
        {
            RequestedName = name;
            RequestedVersion = version;
            return Task.FromResult(Response.FromValue(_key, null));
        }

        public override CryptographyClient GetCryptographyClient(string keyName, string keyVersion = null)
        {
            CryptoName = keyName;
            CryptoVersion = keyVersion;
            return _crypto;
        }
    }

    internal static class TestKeys
    {
        public static KeyVaultKey Create(ECDsa ecdsa, string version = "v1", bool? enabled = true, bool? exportable = false,
            IEnumerable<KeyOperation> keyOps = null, KeyType? keyType = null)
        {
            var jwk = new JsonWebKey(ecdsa, includePrivateParameters: false, keyOps ?? new[] { KeyOperation.Sign, KeyOperation.Verify });
            if (keyType.HasValue) jwk.KeyType = keyType.Value;
            var id = new Uri("https://coffre-test.vault.azure.net/keys/cle-test/" + version);
            KeyProperties properties = KeyModelFactory.KeyProperties(id, new Uri("https://coffre-test.vault.azure.net/"), "cle-test", version);
            properties.Enabled = enabled;
            properties.Exportable = exportable;
            return KeyModelFactory.KeyVaultKey(properties, jwk);
        }

        public static string PublicBase64(ECDsa ecdsa)
        {
            ECParameters p = ecdsa.ExportParameters(false);
            byte[] b = new byte[64];
            Buffer.BlockCopy(p.Q.X, 0, b, 32 - p.Q.X.Length, p.Q.X.Length);
            Buffer.BlockCopy(p.Q.Y, 0, b, 64 - p.Q.Y.Length, p.Q.Y.Length);
            return Convert.ToBase64String(b);
        }
    }
}
