using System;
using System.IO;
using System.Linq;
using LicenceManager.KeyGeneratorApp;
using Xunit;

namespace LicenceManager.KeyGenerator.Tests
{
    // Choix de la paire de signature (Production / Essais). Paires EPHEMERES dans un dossier temporaire.
    public class SigningKeyPairTests : IDisposable
    {
        private const string Passphrase = "phrase de passe de test";
        // Identifiant de produit fictif, propre aux tests.
        private const int ProduitTest = 4242;
        private readonly string _dir = Path.Combine(Path.GetTempPath(), "kg-pairs-" + Guid.NewGuid().ToString("N"));

        public SigningKeyPairTests() => Directory.CreateDirectory(_dir);

        public void Dispose() => Directory.Delete(_dir, true);

        [Fact]
        public void Par_defaut_paire_production_dans_le_dossier_historique()
        {
            var service = new LicenceKeyService();
            Assert.Equal(SigningKeyPair.Production, service.Pair);
            Assert.Equal(LicenceKeyService.DefaultKeyFilePath, service.KeyFilePath);
            Assert.Equal("licence-signing-key.backup.json", service.BackupFileName);
            Assert.Equal("Production", service.PairLabel);
        }

        [Fact]
        public void Paire_essais_a_son_propre_fichier_de_travail_et_de_sauvegarde()
        {
            var service = new LicenceKeyService(_dir);
            Assert.False(service.SelectPair(SigningKeyPair.Essais, () => null));

            Assert.Equal(SigningKeyPair.Essais, service.Pair);
            Assert.Equal(Path.Combine(_dir, "licence-signing-key-essais.json"), service.KeyFilePath);
            Assert.Equal("licence-signing-key-essais.backup.json", service.BackupFileName);
            Assert.Contains("Essais", service.PairLabel);
            Assert.False(service.IsLoaded);
        }

        [Fact]
        public void Changer_de_paire_charge_le_fichier_de_travail_de_chaque_paire()
        {
            // Deux paires distinctes enregistrees comme fichiers de travail (DPAPI).
            var setup = new LicenceKeyService(_dir);
            setup.CreateNewKeyPair();
            setup.SaveKeyFile(setup.KeyFilePath);
            string production = setup.PublicKeyBase64;
            setup.SelectPair(SigningKeyPair.Essais, () => null);
            setup.CreateNewKeyPair();
            setup.SaveKeyFile(setup.KeyFilePath);
            string essais = setup.PublicKeyBase64;
            Assert.NotEqual(production, essais);

            var service = new LicenceKeyService(_dir);
            Assert.True(service.SelectPair(SigningKeyPair.Production, () => null));
            Assert.Equal(production, service.PublicKeyBase64);

            Assert.True(service.SelectPair(SigningKeyPair.Essais, () => null));
            Assert.Equal(essais, service.PublicKeyBase64);
            Assert.Equal(Path.Combine(_dir, "licence-signing-key-essais.json"), service.LoadedPath);

            // La cle emise avec la paire essais n'est valide que pour la cle publique essais.
            string key = service.GenerateKey("Essai", ProduitTest, DateTime.UtcNow.AddDays(30), 0);
            Assert.True(new LicenceValidator(essais).Read(key).Data != null);
            Assert.Null(new LicenceValidator(production).Read(key).Data);
        }

        [Fact]
        public void Changer_de_paire_oublie_la_paire_chargee_si_pas_de_fichier()
        {
            var service = new LicenceKeyService(_dir);
            service.CreateNewKeyPair();
            Assert.True(service.IsLoaded);

            Assert.False(service.SelectPair(SigningKeyPair.Essais, () => null));

            Assert.False(service.IsLoaded);
            Assert.Null(service.LoadedPath);
            Assert.Throws<InvalidOperationException>(() => service.GenerateKey("X", ProduitTest, null, 0));
        }

        [Fact]
        public void Sauvegarde_essais_restauree_par_phrase_de_passe()
        {
            var service = new LicenceKeyService(_dir);
            service.SelectPair(SigningKeyPair.Essais, () => null);
            service.CreateNewKeyPair();
            string backup = Path.Combine(_dir, service.BackupFileName);
            service.ExportBackup(backup, Passphrase);

            var restored = new LicenceKeyService(_dir);
            restored.SelectPair(SigningKeyPair.Essais, () => null);
            Assert.True(restored.LoadKeyFile(backup, () => Passphrase));
            Assert.Equal(service.PublicKeyBase64, restored.PublicKeyBase64);
        }

        [Fact]
        public void Choix_proposes_production_puis_essais()
        {
            Assert.Equal(new[] { SigningKeyPair.Production, SigningKeyPair.Essais }, LicenceKeyService.PairChoices.Select(c => c.Key));
            Assert.Equal(LicenceKeyService.Label(SigningKeyPair.Essais), LicenceKeyService.PairChoices[1].Value);
        }

        [Fact]
        public void TrySelectPair_rend_l_erreur_de_chargement_sans_cle_chargee()
        {
            var service = new LicenceKeyService(_dir);
            service.CreateNewKeyPair();
            File.WriteAllText(Path.Combine(_dir, LicenceKeyService.KeyFileName(SigningKeyPair.Essais)), "{ pas une paire }");

            string error = service.TrySelectPair(SigningKeyPair.Essais, () => null);

            Assert.Contains("n'est pas une paire de clés", error);
            Assert.Equal(SigningKeyPair.Essais, service.Pair);
            Assert.False(service.IsLoaded);
            Assert.Null(service.LoadedPath);
            Assert.Null(service.TrySelectPair(SigningKeyPair.Production, () => null));
        }

        [Fact]
        public void Paire_inconnue_refusee()
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new LicenceKeyService(_dir).SelectPair((SigningKeyPair)42, () => null));
        }
    }
}
