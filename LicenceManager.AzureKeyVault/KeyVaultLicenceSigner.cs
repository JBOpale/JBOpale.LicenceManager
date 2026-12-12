using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Azure.Security.KeyVault.Keys;
using Azure.Security.KeyVault.Keys.Cryptography;

namespace LicenceManager.AzureKeyVault
{
    /// <summary>
    /// Signataire de licences adosse a une cle EC P-256 d'Azure Key Vault : la cle privee ne quitte
    /// jamais le coffre (cle non exportable). Le condense SHA-256 de la charge utile est calcule
    /// localement puis signe par le coffre (algorithme ES256) ; la signature est rendue au format
    /// IEEE P1363 (r puis s, 64 octets), celui des licences.
    /// </summary>
    /// <remarks>
    /// L'identite qui signe n'a besoin que du role « Key Vault Crypto User » sur la cle (operations
    /// get et sign). Exemple :
    /// <code>
    /// var client = new KeyClient(new Uri("https://&lt;coffre&gt;.vault.azure.net/"), new DefaultAzureCredential());
    /// var signer = await KeyVaultLicenceSigner.CreateAsync(client, "&lt;nom-de-la-cle&gt;");
    /// string licence = await new LicenceIssuer(signer).IssueAsync(data);
    /// </code>
    /// </remarks>
    public sealed class KeyVaultLicenceSigner : IAsyncLicenceSigner
    {
        private readonly CryptographyClient _cryptographyClient;

        /// <summary>
        /// Cree un signataire pour <paramref name="key"/> (cle publique deja lue dans le coffre) qui
        /// signe avec <paramref name="cryptographyClient"/>. Ce client doit viser la meme version de
        /// cle : sinon les signatures sont refusees par <see cref="LicenceIssuer"/>, qui les verifie
        /// avec la cle publique lue ici.
        /// </summary>
        /// <exception cref="ArgumentException">Cle qui n'est pas EC P-256, desactivee, exportable ou sans operation sign.</exception>
        public KeyVaultLicenceSigner(KeyVaultKey key, CryptographyClient cryptographyClient)
        {
            PublicKey = ReadPublicKey(key);
            _cryptographyClient = cryptographyClient ?? throw new ArgumentNullException(nameof(cryptographyClient));
            KeyId = key.Id;
        }

        /// <summary>
        /// Lit la cle <paramref name="keyName"/> du coffre (derniere version si
        /// <paramref name="keyVersion"/> est null), verifie qu'elle convient, et cree un signataire
        /// epingle sur cette version precise.
        /// </summary>
        public static async Task<KeyVaultLicenceSigner> CreateAsync(KeyClient keyClient, string keyName,
            string keyVersion = null, CancellationToken cancellationToken = default)
        {
            if (keyClient == null) throw new ArgumentNullException(nameof(keyClient));
            if (string.IsNullOrWhiteSpace(keyName)) throw new ArgumentException("Nom de cle requis.", nameof(keyName));

            KeyVaultKey key = (await keyClient.GetKeyAsync(keyName, keyVersion, cancellationToken).ConfigureAwait(false)).Value;
            ReadPublicKey(key); // refuse une cle inadaptee avant de creer le client de signature
            return new KeyVaultLicenceSigner(key, keyClient.GetCryptographyClient(key.Name, key.Properties.Version));
        }

        /// <summary>Cle publique de la cle du coffre (a embarquer dans les produits).</summary>
        public LicencePublicKey PublicKey { get; }

        /// <summary>Identifiant complet (avec version) de la cle du coffre, ou null s'il est inconnu.</summary>
        public Uri KeyId { get; }

        /// <summary>Signe <paramref name="payload"/> (ES256) et rend 64 octets r puis s.</summary>
        public byte[] Sign(byte[] payload) =>
            ToP1363(_cryptographyClient.Sign(SignatureAlgorithm.ES256, Digest(payload)));

        /// <summary>Version asynchrone de <see cref="Sign(byte[])"/>.</summary>
        public async Task<byte[]> SignAsync(byte[] payload, CancellationToken cancellationToken = default) =>
            ToP1363(await _cryptographyClient.SignAsync(SignatureAlgorithm.ES256, Digest(payload), cancellationToken).ConfigureAwait(false));

        /// <summary>
        /// Verifie qu'une cle du coffre peut signer des licences et retourne sa cle publique (X puis Y,
        /// exportable en Base64 par <see cref="LicencePublicKey.ToBase64"/>, le format attendu par
        /// <c>LicenceValidator</c> en .NET et <c>licmgr::LicenceValidator::Configure</c> en C++).
        /// </summary>
        /// <exception cref="ArgumentException">Cle qui n'est pas EC P-256, desactivee, exportable ou sans operation sign.</exception>
        public static LicencePublicKey ReadPublicKey(KeyVaultKey key)
        {
            if (key == null) throw new ArgumentNullException(nameof(key));
            JsonWebKey jwk = key.Key ?? throw new ArgumentException("Cle Key Vault sans partie publique (JWK).", nameof(key));
            KeyProperties properties = key.Properties;
            if (properties?.Enabled == false)
                throw new ArgumentException("La cle Key Vault est desactivee.", nameof(key));
            if (properties?.Exportable == true)
                throw new ArgumentException("La cle Key Vault est exportable : une cle de signature de licences doit etre non exportable.", nameof(key));

            LicencePublicKey publicKey = ReadPublicKey(jwk.KeyType.ToString(), jwk.CurveName?.ToString(), jwk.X, jwk.Y);
            if (jwk.KeyOps != null && jwk.KeyOps.Count > 0 && !jwk.KeyOps.Contains(KeyOperation.Sign))
                throw new ArgumentException("La cle Key Vault n'autorise pas l'operation sign.", nameof(key));
            return publicKey;
        }

        // Partage avec KeyVaultPublicKeyFile (JWK lue dans un fichier JSON).
        internal static LicencePublicKey ReadPublicKey(string keyType, string curveName, byte[] x, byte[] y)
        {
            if (keyType != KeyType.Ec.ToString() && keyType != KeyType.EcHsm.ToString())
                throw new ArgumentException($"Cle Key Vault de type « {keyType} » : une cle EC P-256 est attendue.");
            if (curveName != KeyCurveName.P256.ToString())
                throw new ArgumentException($"Cle Key Vault sur la courbe « {curveName} » : P-256 est attendue.");
            if (x == null || y == null)
                throw new ArgumentException("Cle Key Vault sans coordonnees X et Y.");
            return LicencePublicKey.FromCoordinates(x, y);
        }

        private static byte[] Digest(byte[] payload)
        {
            if (payload == null) throw new ArgumentNullException(nameof(payload));
            using (SHA256 sha = SHA256.Create())
                return sha.ComputeHash(payload);
        }

        private static byte[] ToP1363(SignResult result)
        {
            if (result?.Signature == null)
                throw new CryptographicException("Key Vault n'a rendu aucune signature.");
            if (result.Algorithm != SignatureAlgorithm.ES256)
                throw new CryptographicException($"Key Vault a signe avec {result.Algorithm} au lieu de ES256.");
            return EcdsaSignatureFormat.ToP1363(result.Signature);
        }
    }
}
