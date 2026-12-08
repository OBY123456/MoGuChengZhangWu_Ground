using System;
using System.Security.Cryptography;
using System.Text;
using System.IO;
using UnityEngine;

//namespace Encryption
//{
/// <summary>
/// AES加密
/// </summary>
public static class AESEncryption
{
    public static readonly string AndroidUrl = @"/storage/emulated/0";

    public static readonly string FolderName = "Cache";

    //默认密钥向量
    private static byte[] _key1 = { 0x12, 0x34, 0x56, 0x78, 0x90, 0xAB, 0xCD, 0xEF, 0x12, 0x34, 0x56, 0x78, 0x90, 0xAB, 0xCD, 0xEF };

    /// <summary>
            /// AES加密算法
            /// </summary>
            /// <param name="plainText">明文字符串</param>
            /// <param name="strKey">密钥</param>
            /// <returns>返回加密后的密文字节数组</returns>
    public static byte[] AESEncrypt(string plainText, string strKey)
    {
        //分组加密算法
        SymmetricAlgorithm des = Rijndael.Create();
        byte[] inputByteArray = Encoding.UTF8.GetBytes(plainText);//得到需要加密的字节数组

        var key = Encoding.UTF8.GetBytes(strKey);
        //设置密钥及密钥向量
        byte[] Key = new byte[32];
        Array.Copy(key, 0, Key, 0, key.Length > 32 ? 32 : key.Length);
        des.Mode = CipherMode.ECB;
        des.KeySize = 256;
        des.BlockSize = 128;
        des.Padding = PaddingMode.PKCS7;
        des.Key = Key;
        des.IV = _key1;
        ICryptoTransform encryptor = des.CreateEncryptor(des.Key, des.IV);
        MemoryStream ms = new MemoryStream();
        CryptoStream cs = new CryptoStream(ms, encryptor, CryptoStreamMode.Write);
        cs.Write(inputByteArray, 0, inputByteArray.Length);
        cs.FlushFinalBlock();
        byte[] cipherBytes = ms.ToArray();//得到加密后的字节数组
        cs.Close();
        ms.Close();
        return cipherBytes;
    }

    /// <summary>
            /// AES解密
            /// </summary>
            /// <param name="cipherText">密文字节数组</param>
            /// <param name="strKey">密钥</param>
            /// <returns>返回解密后的字符串</returns>
    public static string AESDecrypt(byte[] cipherText, string strKey)
    {
        SymmetricAlgorithm des = Rijndael.Create();

        var key = Encoding.UTF8.GetBytes(strKey);
        //设置密钥及密钥向量
        byte[] Key = new byte[32];
        Array.Copy(key, 0, Key, 0, key.Length > 32 ? 32 : key.Length);
        Array.Resize(ref Key, 32);
        des.Mode = CipherMode.ECB;
        des.KeySize = 256;
        des.BlockSize = 128;
        des.Padding = PaddingMode.PKCS7;
        des.Key = Key;
        des.IV = _key1;
        ICryptoTransform encryptor = des.CreateDecryptor(des.Key, des.IV);
        using (MemoryStream msDecrypt = new MemoryStream(cipherText))
        {
            using (CryptoStream csDecrypt = new CryptoStream(msDecrypt, encryptor, CryptoStreamMode.Read))
            {
                using (StreamReader srDecrypt = new StreamReader(csDecrypt, Encoding.UTF8))
                {
                    // Read the decrypted bytes from the decrypting stream
                    // and place them in a string.
                    return srDecrypt.ReadToEnd();
                }
            }
        }
    }

    public static string Encrypt(string plainText, string strKey)
    {
        return Convert.ToBase64String(AESEncrypt(plainText, strKey));
    }

    public static string Decrypt(string plainText, string strKey)
    {
        return AESDecrypt(Convert.FromBase64String(plainText), strKey);
    }

    /// <summary>
    /// 加密
    /// </summary>
    /// <param name="key"></param>
    /// <param name="value"></param>
    /// <param name="AesKey">秘钥</param>
    public static void PlayerSet(string key, string value, string AesKey)
    {
        WriteAllText(key, value + "|" + Encrypt(value, AesKey), "", content => IsValidPlayerContent(content, AesKey));
    }

    /// <summary>
    /// 解密
    /// </summary>
    /// <param name="key"></param>
    /// <param name="AesKey"></param>
    /// <returns></returns>
    public static void PlayerGet(string key, string AesKey, ref string V1, ref string V2)
    {
        string content = ReadAllText(key, "", text => IsValidPlayerContent(text, AesKey));
        if (TryDecodePlayerContent(content, AesKey, out string plainText, out string decryptedText))
        {
            V1 = plainText;
            V2 = decryptedText;
            return;
        }
        V1 = string.Empty;
        V2 = " ";
    }

    private static bool IsValidPlayerContent(string content, string aesKey)
    {
        return TryDecodePlayerContent(content, aesKey, out string plainText, out string decryptedText);
    }

    private static bool TryDecodePlayerContent(string content, string aesKey, out string plainText, out string decryptedText)
    {
        plainText = string.Empty;
        decryptedText = string.Empty;
        if (string.IsNullOrEmpty(content)) return false;
        int separator = content.LastIndexOf('|');
        if (separator < 0 || separator == content.Length - 1) return false;
        try
        {
            string value = content.Substring(0, separator);
            string decrypted = Decrypt(content.Substring(separator + 1), aesKey);
            if (!string.Equals(value, decrypted, StringComparison.Ordinal)) return false;
            plainText = value;
            decryptedText = decrypted;
            return true;
        }
        catch (FormatException) { return false; }
        catch (CryptographicException) { return false; }
        catch (ArgumentException) { return false; }
    }

    // Windows 使用公司目录作为根目录，统一拼接：根目录/Cache/产品名/文件名。
    public static string GetFilePath(string FileName, string FolderName = "")
    {
        string root = Application.platform == RuntimePlatform.Android ? AndroidUrl : Application.persistentDataPath;
        if (Application.platform == RuntimePlatform.WindowsEditor || Application.platform == RuntimePlatform.WindowsPlayer) root = Directory.GetParent(root).FullName;
        string folder = string.IsNullOrWhiteSpace(FolderName) ? AESEncryption.FolderName : FolderName;
        string product = SafePathSegment(Application.productName);
        if (System.IO.Path.IsPathRooted(folder) || folder.Contains("..")) throw new ArgumentException("文件夹必须是相对路径。", "FolderName");
        if (string.IsNullOrWhiteSpace(FileName) || FileName == "." || FileName == ".." || FileName != System.IO.Path.GetFileName(FileName) || FileName.Contains("\\") || FileName.Contains("/")) throw new ArgumentException("请只传文件名。", "FileName");
        return System.IO.Path.Combine(root, folder, product, FileName);
    }

    private static string SafePathSegment(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "Unnamed";
        char[] invalid = System.IO.Path.GetInvalidFileNameChars();
        StringBuilder result = new StringBuilder();
        foreach (char c in value) result.Append(c == '/' || c == '\\' || c < 32 || Array.IndexOf(invalid, c) >= 0 ? '_' : c);
        string segment = result.ToString().Trim().Trim('.');
        return string.IsNullOrEmpty(segment) ? "Unnamed" : segment;
    }

    private static readonly object FileLock = new object();

    // 保留 FileHandle 编解码；validator 可额外检查 JSON、配置字段或解密结果。
    public static void WriteAllText(string FileName, string Content, string FolderName = "")
    {
        WriteAllText(FileName, Content, FolderName, null);
    }

    public static void WriteAllText(string FileName, string Content, string FolderName, Func<string, bool> validator)
    {
        string filePath = GetFilePath(FileName, FolderName);
        lock (FileLock)
        {
            if (!IsValidContent(Content, validator)) throw new ArgumentException("配置内容为空或校验失败，未保存。", "Content");
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(filePath));
            string pendingPath = filePath + ".Writing";
            string backupPath = filePath + ".Temp";
            string backupPendingPath = backupPath + ".Writing";
            try
            {
                FileHandle.WriteAllText(pendingPath, Content);
                VerifyWrittenFile(pendingPath, Content, validator);
                // 只有可读取且校验通过的旧主文件才能更新备份。
                if (TryReadValidFile(filePath, validator, out string previousContent))
                {
                    File.Copy(filePath, backupPendingPath, true);
                    VerifyWrittenFile(backupPendingPath, previousContent, validator);
                    CommitFile(backupPendingPath, backupPath);
                }
                CommitFile(pendingPath, filePath);
            }
            finally
            {
                CleanupPendingFile(pendingPath);
                CleanupPendingFile(backupPendingPath);
            }
        }
    }

    public static string ReadAllText(string FileName, string FolderName = "")
    {
        return ReadAllText(FileName, FolderName, null);
    }

    public static string ReadAllText(string FileName, string FolderName, Func<string, bool> validator)
    {
        string filePath = GetFilePath(FileName, FolderName);
        lock (FileLock)
        {
            if (TryReadValidFile(filePath, validator, out string content)) return content;
            string backupPath = filePath + ".Temp";
            if (TryReadValidFile(backupPath, validator, out content))
            {
                Debug.LogWarning($"[ReadAllText] 主文件不可用，使用备份: {backupPath}");
                TryRestoreMainFile(filePath, backupPath, content, validator);
                return content;
            }
            Debug.LogWarning($"[ReadAllText] 主文件和备份均不可用，返回空字符串: {filePath}");
            return string.Empty;
        }
    }

    private static bool IsValidContent(string content, Func<string, bool> validator)
    {
        return !string.IsNullOrWhiteSpace(content) && (validator == null || validator(content));
    }

    private static bool TryReadValidFile(string filePath, Func<string, bool> validator, out string content)
    {
        content = string.Empty;
        if (!File.Exists(filePath)) return false;
        try
        {
            string value = FileHandle.ReadAllText(filePath);
            if (!IsValidContent(value, validator))
            {
                Debug.LogWarning($"[配置读取] 内容为空或校验失败: {filePath}");
                return false;
            }
            content = value;
            return true;
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[配置读取] 读取或校验失败: {filePath}，{ex.Message}");
            return false;
        }
    }

    private static void VerifyWrittenFile(string filePath, string expectedContent, Func<string, bool> validator)
    {
        if (!TryReadValidFile(filePath, validator, out string content) || !string.Equals(content, expectedContent, StringComparison.Ordinal)) throw new IOException("写入后校验失败: " + filePath);
    }

    // 同目录优先替换；不支持替换时改用删除后重命名，读取端可从备份恢复。
    private static void CommitFile(string pendingPath, string filePath)
    {
        if (!File.Exists(filePath))
        {
            File.Move(pendingPath, filePath);
            return;
        }
        try
        {
            File.Replace(pendingPath, filePath, null);
            return;
        }
        catch (NotSupportedException) { }
        catch (IOException)
        {
            if (!File.Exists(pendingPath)) throw;
        }
        File.Delete(filePath);
        File.Move(pendingPath, filePath);
    }

    private static void TryRestoreMainFile(string filePath, string backupPath, string content, Func<string, bool> validator)
    {
        string pendingPath = filePath + ".Writing";
        try
        {
            // 不调用 WriteAllText，防止恢复时把损坏的主文件写回备份。
            File.Copy(backupPath, pendingPath, true);
            VerifyWrittenFile(pendingPath, content, validator);
            CommitFile(pendingPath, filePath);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[配置恢复] 已读取备份，但恢复主文件失败: {filePath}，{ex.Message}");
        }
        finally
        {
            CleanupPendingFile(pendingPath);
        }
    }

    private static void CleanupPendingFile(string filePath)
    {
        try
        {
            if (File.Exists(filePath)) File.Delete(filePath);
        }
        catch (Exception ex)
        {
            Debug.LogWarning($"[配置清理] 清理待写文件失败: {filePath}，{ex.Message}");
        }
    }

    public static bool Exists(string FileName, string FolderName = "")
    {
        string filePath = GetFilePath(FileName, FolderName);
        lock (FileLock) return File.Exists(filePath) || File.Exists(filePath + ".Temp");
    }

    public static void Delete(string FileName, string FolderName = "")
    {
        string filePath = GetFilePath(FileName, FolderName);
        lock (FileLock)
        {
            if (File.Exists(filePath)) File.Delete(filePath);
            if (File.Exists(filePath + ".Temp")) File.Delete(filePath + ".Temp");
        }
    }

    public static DateTime ToBeiJingTime(this DateTime time)
    {
        return TimeZoneInfo.ConvertTimeBySystemTimeZoneId(time, "China Standard Time");
    }
}

//}
