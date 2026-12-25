using System.Security.Cryptography;
using System.Text;
using TestPilot.Database;

namespace TestPilot.Api.Repositories.Storage;

public sealed partial class TestPilotStore
{
    private sealed partial class Attachments
    {
        // 密钥不登记为可下载附件。恢复时必须同时恢复服务端密钥。
        private byte[] PrivateKey(bool create)
        {
            var path = Path.Combine(store.Settings.ProjectDataRoot, "environment.key");
            if (!File.Exists(path) && create)
            {
                if (db.Queryable<AttachmentRow>().Any(x => x.Kind == "private"))
                    throw new InvalidDataException("请先恢复环境配置密钥。");
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                using var stream = new FileStream(path, options);
                stream.Write(RandomNumberGenerator.GetBytes(32));
                stream.Flush(true);
            }
            if (!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new InvalidDataException("环境配置密钥缺失或路径不安全，请从备份恢复。");
            return File.ReadAllBytes(path);
        }

        public TestPilotEnvironment ReadPrivate(string path, string id)
        {
            var data = Read(path, "private");
            if (data.Length < 28) throw new InvalidDataException("环境配置密文无效。");
            var plain = new byte[data.Length - 28];
            using var cipher = new AesGcm(PrivateKey(false), 16);
            cipher.Decrypt(data.AsSpan(0, 12), data.AsSpan(28), data.AsSpan(12, 16), plain,
                Encoding.UTF8.GetBytes($"{projectId}/{id}"));
            return Decode<TestPilotEnvironment>(plain);
        }

        public string WritePrivate(TestPilotEnvironment env, string? previous)
        {
            var plain = Bytes(env);
            if (previous != null && Bytes(ReadPrivate(previous, env.Id)).SequenceEqual(plain)) return previous;
            var data = new byte[plain.Length + 28];
            RandomNumberGenerator.Fill(data.AsSpan(0, 12));
            using var cipher = new AesGcm(PrivateKey(true), 16);
            cipher.Encrypt(data.AsSpan(0, 12), plain, data.AsSpan(28), data.AsSpan(12, 16),
                Encoding.UTF8.GetBytes($"{projectId}/{env.Id}"));
            return Put("private", data, extension: ".enc");
        }
    }
}
