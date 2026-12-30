using System.Security.Cryptography;
using System.Text;
using MaxaBackup.Core.Infrastructure;
using MaxaBackup.Core.Update;

// MaxaSign – the Maxa Soft update key.
//   MaxaSign keygen <key folder>                   new key: encrypted private key + password file + public key
//   MaxaSign sign <installer.exe> <version> <key folder>   writes <installer.exe>.sig
// The key folder holds:  maxabackup-update-key.pem  (private key, encrypted with the password)
//                        maxabackup-update-key.pub.txt (public key, goes into UpdatePackage.TrustedKeys)
//                        PasswordFile – first line is the password.

const string KeyFile = "maxabackup-update-key.pem";
const string PubFile = "maxabackup-update-key.pub.txt";
const string PasswordFile = "MaxaBackup – ключ за подписване на обновления (парола).txt";

try
{
    if (args.Length == 2 && args[0] == "keygen") return KeyGen(args[1]);
    if (args.Length == 4 && args[0] == "sign") return SignFile(args[1], args[2], args[3]);
    Console.Error.WriteLine("Usage: MaxaSign keygen <key folder> | MaxaSign sign <installer.exe> <version> <key folder>");
    return 2;
}
catch (Exception ex)
{
    Console.Error.WriteLine("MaxaSign: " + ex.Message);
    return 1;
}

static int KeyGen(string folder)
{
    Directory.CreateDirectory(folder);
    var keyPath = Path.Combine(folder, KeyFile);
    if (File.Exists(keyPath)) throw new IOException("A key already exists here; it is never overwritten: " + keyPath);

    const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
    var password = new string(Enumerable.Range(0, 28).Select(_ => alphabet[RandomNumberGenerator.GetInt32(alphabet.Length)]).ToArray());

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var pbe = new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000);
    File.WriteAllText(keyPath, key.ExportEncryptedPkcs8PrivateKeyPem(password, pbe));
    var pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    var id = UpdatePackage.KeyId(key.ExportSubjectPublicKeyInfo());
    File.WriteAllText(Path.Combine(folder, PubFile), pub + Environment.NewLine);
    File.WriteAllText(Path.Combine(folder, PasswordFile), string.Join(Environment.NewLine,
        password,
        "",
        "Горе (първият ред) е паролата на ключа за подписване на обновленията на MaxaBackup.",
        $"Ключ: {KeyFile} (в тази папка), номер на ключа: {id}. Направен на {DateTime.Now:dd.MM.yyyy HH:mm} на {Environment.MachineName}.",
        "С него build.ps1 подписва инсталатора; програмата на сървъра пуска обновление отдалеч само ако е подписано с този ключ.",
        "Ако ключът и паролата попаднат у чужд човек, той може да направи „обновление“, което сървърът ще приеме – тогава се прави нов ключ.",
        "Не се трие и не се презаписва: без него следващите версии не могат да обновяват отдалеч вече инсталираните.",
        "") , new UTF8Encoding(true));
    Console.WriteLine("Public key: " + pub);
    Console.WriteLine("Key id: " + id);
    return 0;
}

static int SignFile(string setup, string version, string folder)
{
    var password = File.ReadLines(Path.Combine(folder, PasswordFile)).First().Trim();
    using var key = ECDsa.Create();
    key.ImportFromEncryptedPem(File.ReadAllText(Path.Combine(folder, KeyFile)), password);
    var file = File.ReadAllBytes(setup);
    var sig = UpdatePackage.Sign(file, version, key);
    var check = UpdatePackage.Check(file, sig, new Version(0, 0, 0), UpdatePackage.TrustedKeys, out _);
    if (check is not null) throw new InvalidOperationException("The signature does not check with the program's keys: " + check);
    JsonStore.Save(setup + UpdatePackage.SignatureExtension, sig);
    Console.WriteLine($"Signed: {setup} ({version}, key {sig.KeyId})");
    return 0;
}
