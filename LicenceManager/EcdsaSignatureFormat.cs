using System;
using System.Security.Cryptography;

namespace LicenceManager
{
    /// <summary>
    /// Mise au format des signatures ECDSA P-256 : les licences contiennent r puis s sur 32 octets
    /// chacun (IEEE P1363, 64 octets). Certains signataires (HSM, API de chiffrement) rendent la
    /// signature en DER (SEQUENCE de deux INTEGER) : elle est convertie ici.
    /// </summary>
    public static class EcdsaSignatureFormat
    {
        /// <summary>Taille d'une signature P-256 au format IEEE P1363.</summary>
        public const int P1363Size = LicencePublicKey.SignatureSize;

        private const int CoordinateSize = P1363Size / 2;

        /// <summary>
        /// Retourne la signature au format IEEE P1363 (64 octets). Une entree de 64 octets est
        /// consideree comme deja au format P1363 (copie) ; toute autre longueur doit etre une
        /// signature DER valide.
        /// </summary>
        /// <exception cref="CryptographicException">Signature ni P1363 ni DER P-256 valide.</exception>
        public static byte[] ToP1363(byte[] signature)
        {
            if (signature == null) throw new ArgumentNullException(nameof(signature));
            if (signature.Length == P1363Size) return (byte[])signature.Clone();

            int pos = 0;
            if (ReadByte(signature, ref pos) != 0x30) throw Invalid("SEQUENCE attendue");
            int seqLength = ReadLength(signature, ref pos);
            if (pos + seqLength != signature.Length) throw Invalid("longueur de SEQUENCE incoherente");

            byte[] result = new byte[P1363Size];
            ReadInteger(signature, ref pos, result, 0);
            ReadInteger(signature, ref pos, result, CoordinateSize);
            if (pos != signature.Length) throw Invalid("donnees en trop apres s");
            return result;
        }

        private static void ReadInteger(byte[] der, ref int pos, byte[] output, int offset)
        {
            if (ReadByte(der, ref pos) != 0x02) throw Invalid("INTEGER attendu");
            int length = ReadLength(der, ref pos);
            if (length == 0 || pos + length > der.Length) throw Invalid("longueur d'INTEGER incoherente");
            if ((der[pos] & 0x80) != 0) throw Invalid("entier negatif");

            // Zeros de tete (signe DER ou valeur courte) retires, puis cadrage a droite sur 32 octets.
            int start = pos, end = pos + length;
            while (start < end - 1 && der[start] == 0) start++;
            int significant = end - start;
            if (significant > CoordinateSize) throw Invalid("entier de plus de 32 octets");
            Buffer.BlockCopy(der, start, output, offset + CoordinateSize - significant, significant);
            pos = end;
        }

        // Une signature P-256 en DER fait au plus 72 octets : toutes ses longueurs tiennent sur un
        // octet (forme courte). La forme longue n'est jamais minimale ici, donc refusee.
        private static int ReadLength(byte[] der, ref int pos)
        {
            int length = ReadByte(der, ref pos);
            if (length >= 0x80) throw Invalid("longueur DER en forme longue");
            return length;
        }

        private static int ReadByte(byte[] der, ref int pos)
        {
            if (pos >= der.Length) throw Invalid("signature tronquee");
            return der[pos++];
        }

        private static CryptographicException Invalid(string reason) =>
            new CryptographicException("Signature ECDSA P-256 invalide (ni P1363 64 octets, ni DER) : " + reason + ".");
    }
}
