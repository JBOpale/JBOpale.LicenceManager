using System;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using Xunit;

namespace LicenceManager.AzureKeyVault.Tests
{
    // Point d'entree de LicenceManager.AzureKeyVault.Tool (dotnet run --project ... -- --jwk <fichier>).
    public class ToolTests
    {
        private static int RunTool(params string[] args) =>
            (int)Assembly.Load("LicenceManager.AzureKeyVault.Tool").EntryPoint.Invoke(null, new object[] { args });

        [Fact]
        public void Tool_WithoutArguments_PrintsUsageAndReturns2()
        {
            Assert.Equal(2, RunTool());
        }

        [Fact]
        public void Tool_WithJwkFile_Returns0()
        {
            using ECDsa ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            ECParameters p = ecdsa.ExportParameters(false);
            string path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "{ \"kty\": \"EC\", \"crv\": \"P-256\", \"x\": \"" + Convert.ToBase64String(p.Q.X)
                    + "\", \"y\": \"" + Convert.ToBase64String(p.Q.Y) + "\" }");
                Assert.Equal(0, RunTool("--jwk", path));
            }
            finally
            {
                File.Delete(path);
            }
        }
    }
}
