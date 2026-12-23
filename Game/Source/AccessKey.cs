using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace AudioDrive {
    sealed class AccessKey {
        const string Payload="AudioDrive.Admin.Access.v1";
        const string PublicKey="<RSAKeyValue><Modulus>nfZeEDb6+Ytjorkx5hULTMs+jGjpM6eKfmwbPDz3R1hTyoINoM4vMY4+6WF2JMkg9A1V1/P0LCD9Cpes55vGtdTc6qmNN3Y7qiPqrmqFZZpb6mODXOwEXmASuipxGckl1jFMj3pjzE1JvRvtkCE5ZENpNrRvEGOkIeH8PnRWjINayhFarXaz9JsmbSm2l2lSvWLHCNuUdKVFmOpwtBowNBzxljilG5PTRFB1lvPDDYoMvWwOhRvJxPsBMOfSsqX4TMFd2XkEs7lvnMbA0hnEOsb17Unqu60zNIcIvBd7yZZ16S3DB5jJSYYh/B0/ZnPL1OdEfO6FHyUsuTCEG3CDOOrzQtdLuEzf90uIJTn+sXj2m0skVZ/aeFWzunJLk3m6f7s2gW+gyCXwX7n1pzWTCmyMvoovUb5Xxe7zZF4QfiDp2FuLrhUQdIZLXJiyH8a8pRonomGh+PGOXGRdiHEO+/yDFnayuWXdWDTMmTd8Wzp3SalFNyYeOxjNrVFqn7/l</Modulus><Exponent>AQAB</Exponent></RSAKeyValue>";
        internal bool Enabled { get; private set; }

        internal bool Toggle(string root) {
            if(Enabled) { Enabled=false; return true; }
            Enabled=IsValid(root);
            return Enabled;
        }

        internal static bool IsValid(string root) {
            try {
                using(var stream=File.OpenRead(Path.Combine(root,"Admin.key"))) {
                    if(stream.Length!=Payload.Length+1+512) return false;
                    var data=new byte[(int)stream.Length];
                    int offset=0;
                    while(offset<data.Length) {
                        int count=stream.Read(data,offset,data.Length-offset);
                        if(count==0) return false;
                        offset+=count;
                    }
                    string text=Encoding.ASCII.GetString(data);
                    if(!text.StartsWith(Payload+".",StringComparison.Ordinal)) return false;
                    byte[] signature=Convert.FromBase64String(text.Substring(Payload.Length+1));
                    if(signature.Length!=384) return false;
                    using(var rsa=new RSACryptoServiceProvider(new CspParameters(24))) {
                        rsa.PersistKeyInCsp=false;
                        rsa.FromXmlString(PublicKey);
                        return rsa.VerifyData(Encoding.UTF8.GetBytes(Payload),CryptoConfig.MapNameToOID("SHA256"),signature);
                    }
                }
            } catch(IOException) { return false; }
            catch(UnauthorizedAccessException) { return false; }
            catch(FormatException) { return false; }
            catch(CryptographicException) { return false; }
        }
    }
}