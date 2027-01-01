using System;
using System.IO;
using System.Reflection;

namespace ProjetInfo
{
    internal static class EmbeddedServerFiles
    {
        internal static Stream OpenRead(string name)
        {
            string resourceName = "ServerHome.Scriptsh." + name;
            Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
            if (stream == null)
                throw new InvalidOperationException(AppLanguage.Text("The embedded server file is missing: ", "Le fichier serveur intégré est introuvable : ") + name);
            return stream;
        }

        internal static byte[] ReadAllBytes(string name)
        {
            using (Stream stream = OpenRead(name))
            using (var buffer = new MemoryStream())
            {
                stream.CopyTo(buffer);
                return buffer.ToArray();
            }
        }
    }
}
