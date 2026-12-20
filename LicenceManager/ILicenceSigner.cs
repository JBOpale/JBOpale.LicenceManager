using System.Threading;
using System.Threading.Tasks;

namespace LicenceManager
{
    /// <summary>
    /// Signataire de licences : detient (ou pilote) la cle privee ECDSA P-256. Implemente par
    /// <see cref="LicenceSigningKey"/> (cle locale) et par des signataires externes (coffre de cles,
    /// HSM) dont la cle privee ne sort jamais.
    /// </summary>
    public interface ILicenceSigner
    {
        /// <summary>
        /// Cle publique correspondante (X puis Y), ou null si le signataire ne la connait pas.
        /// Quand elle est connue, <see cref="LicenceIssuer"/> verifie chaque signature avec elle
        /// avant de rendre la cle de licence.
        /// </summary>
        LicencePublicKey PublicKey { get; }

        /// <summary>
        /// Signe <paramref name="payload"/> en ECDSA P-256 / SHA-256 (le condense SHA-256 est calcule
        /// sur <paramref name="payload"/> tel quel). Retourne la signature au format IEEE P1363
        /// (r puis s, 64 octets) ; une signature DER est aussi acceptee par <see cref="LicenceIssuer"/>,
        /// qui la convertit.
        /// </summary>
        byte[] Sign(byte[] payload);
    }

    /// <summary>Signataire disposant aussi d'une API asynchrone (signataire distant, par exemple).</summary>
    public interface IAsyncLicenceSigner : ILicenceSigner
    {
        /// <summary>Version asynchrone de <see cref="ILicenceSigner.Sign(byte[])"/>, meme format de retour.</summary>
        Task<byte[]> SignAsync(byte[] payload, CancellationToken cancellationToken = default);
    }
}
