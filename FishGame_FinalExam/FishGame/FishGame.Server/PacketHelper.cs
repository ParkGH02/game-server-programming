using System;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace FishGame.Server
{
    // TCP 패킷 주고받기
    // 패킷 모양: [본문 길이 4바이트][JSON 본문]
    // 서버, 테스트 클라 둘 다 이 파일을 씀
    public static class PacketHelper
    {
        private const int HEADER_SIZE = 4;
        private const int MAX_BODY = 65535;   // 이보다 크면 비정상 패킷으로 보고 끊음

        // 보내기: 객체 -> JSON -> 바이트 -> [길이][본문]
        public static async Task SendAsync(Socket socket, object packet)
        {
            string json = JsonConvert.SerializeObject(packet);
            byte[] body = Encoding.UTF8.GetBytes(json);
            byte[] header = BitConverter.GetBytes(body.Length);

            byte[] buffer = new byte[HEADER_SIZE + body.Length];
            Array.Copy(header, 0, buffer, 0, HEADER_SIZE);
            Array.Copy(body, 0, buffer, HEADER_SIZE, body.Length);

            await socket.SendAsync(buffer, SocketFlags.None);
        }

        // 받기: 길이 4바이트 먼저 -> 그 길이만큼 본문 -> 문자열
        // 연결이 끊겼거나 길이가 이상하면 null
        public static async Task<string?> ReceiveAsync(Socket socket)
        {
            // 1. 길이
            byte[]? header = await ReceiveExactAsync(socket, HEADER_SIZE);
            if (header == null) return null;

            int bodyLength = BitConverter.ToInt32(header, 0);
            if (bodyLength <= 0 || bodyLength > MAX_BODY)
            {
                Console.WriteLine($"[경고] 비정상 패킷 길이 {bodyLength}");
                return null;
            }

            // 2. 본문
            byte[]? body = await ReceiveExactAsync(socket, bodyLength);
            if (body == null) return null;

            return Encoding.UTF8.GetString(body);
        }

        // count 바이트를 다 받을 때까지 반복 (TCP는 잘려서 올 수 있음)
        // 0바이트가 오면 상대가 끊은 것 -> null
        private static async Task<byte[]?> ReceiveExactAsync(Socket socket, int count)
        {
            byte[] buffer = new byte[count];
            int received = 0;

            while (received < count)
            {
                int n = await socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer, received, count - received),
                    SocketFlags.None);

                if (n == 0) return null;
                received += n;
            }

            return buffer;
        }
    }
}