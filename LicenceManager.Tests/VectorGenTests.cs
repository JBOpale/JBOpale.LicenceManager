#if NET8_0_OR_GREATER
using System;
using System.IO;
using System.Reflection;
using Xunit;

namespace LicenceManager.Tests
{
    // LicenceManagerCpp/tools/vectorgen : regenere les vecteurs du test C++ dans un fichier temporaire
    // (jamais test_vectors.h du depot). Le generateur revalide chaque vecteur avec LicenceValidator et
    // rend 1 en cas d'ecart.
    public class VectorGenTests
    {
        private static int RunVectorGen(params string[] args) =>
            (int)Assembly.Load("LicenceManager.VectorGen").EntryPoint.Invoke(null, new object[] { args });

        [Fact]
        public void Generates_consistent_vectors_including_external_signer()
        {
            string path = Path.Combine(Path.GetTempPath(), "vectors-" + Guid.NewGuid().ToString("N") + ".h");
            try
            {
                Assert.Equal(0, RunVectorGen(path));
                string header = File.ReadAllText(path);
                Assert.Contains("\"signataire_externe_der\"", header);
                Assert.Contains("\"complete_valide\"", header);
            }
            finally
            {
                File.Delete(path);
            }
        }

        [Fact]
        public void Prints_machine_code()
        {
            Assert.Equal(0, RunVectorGen("--machine-code"));
        }
    }
}
#endif
