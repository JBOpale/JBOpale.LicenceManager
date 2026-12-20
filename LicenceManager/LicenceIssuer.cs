using System;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace LicenceManager
{
    /// <summary>
    /// Emet des cles de licence signees. Reserve a l'outil interne ou au serveur d'emission : la
    /// signature est deleguee a un <see cref="ILicenceSigner"/> (cle locale <see cref="LicenceSigningKey"/>
    /// ou signataire externe dont la cle privee ne sort pas, comme un coffre de cles).
    /// </summary>
    public sealed class LicenceIssuer
    {
        private readonly ILicenceSigner _signer;

        /// <summary>Cree un emetteur a partir de la paire de cles de signature.</summary>
        public LicenceIssuer(LicenceSigningKey key)
            : this((ILicenceSigner)(key ?? throw new ArgumentNullException(nameof(key))))
        {
        }

        /// <summary>
        /// Cree un emetteur qui fait signer par <paramref name="signer"/>. Si le signataire connait sa
        /// cle publique, chaque signature est verifiee avant d'etre rendue.
        /// </summary>
        public LicenceIssuer(ILicenceSigner signer)
        {
            _signer = signer ?? throw new ArgumentNullException(nameof(signer));
        }

        /// <summary>Cle publique du signataire (a embarquer dans les produits), ou null si inconnue.</summary>
        public LicencePublicKey PublicKey => _signer.PublicKey;

        /// <summary>
        /// Signe <paramref name="data"/> et retourne la cle texte. Si <see cref="LicenceData.LicenceId"/>
        /// vaut 0, un identifiant aleatoire est tire et ecrit dans <paramref name="data"/>.
        /// </summary>
        /// <exception cref="CryptographicException">
        /// Signature mal formee, ou qui ne correspond pas a la cle publique du signataire.
        /// </exception>
        public string Issue(LicenceData data)
        {
            byte[] payload = Prepare(data);
            return Assemble(payload, _signer.Sign(payload));
        }

        /// <summary>
        /// Version asynchrone de <see cref="Issue(LicenceData)"/> : utilise
        /// <see cref="IAsyncLicenceSigner.SignAsync"/> si le signataire la propose, sinon la signature
        /// synchrone.
        /// </summary>
        public async Task<string> IssueAsync(LicenceData data, CancellationToken cancellationToken = default)
        {
            byte[] payload = Prepare(data);
            byte[] signature = _signer is IAsyncLicenceSigner asyncSigner
                ? await asyncSigner.SignAsync(payload, cancellationToken).ConfigureAwait(false)
                : _signer.Sign(payload);
            return Assemble(payload, signature);
        }

        private static byte[] Prepare(LicenceData data)
        {
            if (data == null) throw new ArgumentNullException(nameof(data));
            if (data.LicenceId == 0) data.LicenceId = NewLicenceId();
            return data.ToBytes();
        }

        private string Assemble(byte[] payload, byte[] rawSignature)
        {
            if (rawSignature == null) throw new CryptographicException("Le signataire n'a rendu aucune signature.");
            byte[] signature = EcdsaSignatureFormat.ToP1363(rawSignature);

            // Une signature d'une autre cle (version de cle inattendue, mauvais coffre...) donnerait
            // des licences refusees par tous les produits : on le detecte a l'emission.
            LicencePublicKey publicKey = _signer.PublicKey;
            if (publicKey != null && !publicKey.Verify(payload, signature))
                throw new CryptographicException("La signature rendue ne correspond pas a la cle publique du signataire.");

            byte[] raw = new byte[payload.Length + signature.Length];
            Buffer.BlockCopy(payload, 0, raw, 0, payload.Length);
            Buffer.BlockCopy(signature, 0, raw, payload.Length, signature.Length);
            return LicenceKeyCodec.Encode(raw);
        }

        private static ulong NewLicenceId()
        {
            byte[] b = new byte[8];
            using (RandomNumberGenerator rng = RandomNumberGenerator.Create())
            {
                ulong id;
                do
                {
                    rng.GetBytes(b);
                    id = BitConverter.ToUInt64(b, 0);
                } while (id == 0);
                return id;
            }
        }
    }
}
