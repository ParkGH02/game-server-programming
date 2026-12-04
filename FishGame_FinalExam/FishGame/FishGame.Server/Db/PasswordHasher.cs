using System;
using System.Security.Cryptography;

namespace FishGame.Server
{
    // 비밀번호 해시 (PBKDF2, .NET에 들어 있어서 패키지 필요 없음)
    // 저장 모양: "반복횟수.소금.해시" (소금, 해시는 Base64)
    // 소금이 사람마다 달라서 같은 비번이라도 저장되는 값이 다름
    public static class PasswordHasher
    {
        private const int SALT_SIZE = 16;          // 바이트
        private const int HASH_SIZE = 32;          // 바이트 (SHA256)
        private const int ITERATIONS = 100_000;    // 많을수록 하나씩 대입해 보는 공격이 느려짐

        // 가입할 때: 비번 -> 저장할 문자열
        public static string Hash(string password)
        {
            byte[] salt = RandomNumberGenerator.GetBytes(SALT_SIZE);
            byte[] hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, ITERATIONS, HashAlgorithmName.SHA256, HASH_SIZE);

            return $"{ITERATIONS}.{Convert.ToBase64String(salt)}.{Convert.ToBase64String(hash)}";
        }

        // 로그인할 때: 입력한 비번이 저장된 값과 맞나
        public static bool Verify(string password, string stored)
        {
            // 1. 저장된 값 나누기 (반복횟수, 소금, 해시)
            string[] parts = stored.Split('.');
            if (parts.Length != 3 || !int.TryParse(parts[0], out int iterations)) return false;

            byte[] salt;
            byte[] expected;
            try
            {
                salt = Convert.FromBase64String(parts[1]);
                expected = Convert.FromBase64String(parts[2]);
            }
            catch (FormatException)
            {
                return false;
            }

            // 2. 같은 소금, 같은 횟수로 다시 계산해서 비교
            byte[] actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, iterations, HashAlgorithmName.SHA256, expected.Length);
            return CryptographicOperations.FixedTimeEquals(actual, expected);
        }
    }
}