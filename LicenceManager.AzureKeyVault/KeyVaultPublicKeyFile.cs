using System;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace LicenceManager.AzureKeyVault
{
    /// <summary>
    /// Lit la cle publique d'une cle Key Vault depuis le JSON rendu par
    /// <c>az keyvault key show</c> (objet avec « key » et « attributes ») ou depuis une JWK seule.
    /// Ce JSON ne contient aucun secret : seulement les coordonnees publiques X et Y.
    /// Memes controles que <see cref="KeyVaultLicenceSigner.ReadPublicKey(Azure.Security.KeyVault.Keys.KeyVaultKey)"/>.
    /// </summary>
    public static class KeyVaultPublicKeyFile
    {
        /// <summary>Lit la cle publique contenue dans <paramref name="json"/>.</summary>
        /// <exception cref="ArgumentException">JSON illisible, ou cle qui ne convient pas (pas EC P-256, desactivee, exportable, sans sign).</exception>
        public static LicencePublicKey Parse(string json)
        {
            if (json == null) throw new ArgumentNullException(nameof(json));
            JsonDocument doc;
            try { doc = JsonDocument.Parse(json); }
            catch (JsonException ex) { throw new ArgumentException("JSON illisible : " + ex.Message, nameof(json)); }

            using (doc)
            {
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new ArgumentException("Objet JSON attendu.", nameof(json));
                JsonElement jwk = root.TryGetProperty("key", out JsonElement k) && k.ValueKind == JsonValueKind.Object ? k : root;

                if (root.TryGetProperty("attributes", out JsonElement attributes) && attributes.ValueKind == JsonValueKind.Object)
                {
                    if (IsFalse(attributes, "enabled"))
                        throw new ArgumentException("La cle Key Vault est desactivee.", nameof(json));
                    if (IsTrue(attributes, "exportable"))
                        throw new ArgumentException("La cle Key Vault est exportable : une cle de signature de licences doit etre non exportable.", nameof(json));
                }

                LicencePublicKey publicKey = KeyVaultLicenceSigner.ReadPublicKey(
                    GetString(jwk, "kty"), GetString(jwk, "crv"), Base64Url(jwk, "x"), Base64Url(jwk, "y"));
                if ((jwk.TryGetProperty("key_ops", out JsonElement ops) || jwk.TryGetProperty("keyOps", out ops)) && ops.ValueKind == JsonValueKind.Array && ops.GetArrayLength() > 0
                    && !ops.EnumerateArray().Any(o => o.ValueKind == JsonValueKind.String && o.GetString() == "sign"))
                    throw new ArgumentException("La cle Key Vault n'autorise pas l'operation sign.", nameof(json));
                return publicKey;
            }
        }

        /// <summary>
        /// Point d'entree de l'outil en ligne de commande : <c>--jwk &lt;fichier&gt;</c> affiche la cle
        /// publique en Base64 (X puis Y) et son empreinte. Retourne le code de sortie.
        /// </summary>
        public static int Run(string[] args, TextWriter output, TextWriter error)
        {
            if (args == null || args.Length != 2 || args[0] != "--jwk")
            {
                error.WriteLine("Usage : --jwk <fichier JSON de « az keyvault key show » ou JWK publique>");
                return 2;
            }

            LicencePublicKey key;
            try
            {
                key = Parse(File.ReadAllText(args[1]));
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
            {
                error.WriteLine("Erreur : " + ex.Message);
                return 1;
            }

            output.WriteLine("Cle publique (Base64, X puis Y) : " + key.ToBase64());
            output.WriteLine("Empreinte : " + key.Fingerprint);
            return 0;
        }

        private static bool IsTrue(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;

        private static bool IsFalse(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.False;

        private static string GetString(JsonElement e, string name) =>
            e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static byte[] Base64Url(JsonElement e, string name)
        {
            string s = GetString(e, name);
            if (s == null) return null;
            s = s.Replace('-', '+').Replace('_', '/');
            switch (s.Length % 4)
            {
                case 2: s += "=="; break;
                case 3: s += "="; break;
            }
            try { return Convert.FromBase64String(s); }
            catch (FormatException) { throw new ArgumentException($"Coordonnee « {name} » : Base64url invalide."); }
        }
    }
}
