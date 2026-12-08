using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace FishGame.Server
{
    // UDP 7778: 이동 입력 받기, 위치(STATE) 보내기
    // 흐름: 받기 -> 형식 검사 -> 보낸 사람 찾기 -> 출처 검사 -> HELLO면 주소 등록 / MOVE면 그 사람 큐에 넣기
    // 실제 이동은 GameLoop 틱에서 함 (여기서는 큐에 넣기만)
    public class UdpServer
    {
        public const int UDP_PORT = 7778;
        public const int MAX_PENDING = 5;   // 사람별로 쌓아 둘 입력 수. 넘으면 옛것 버림
        private const int BUFFER_SIZE = 1024;

        private Socket _socket = null!;

        public void Start()
        {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.Bind(new IPEndPoint(GameServer.ListenAddress, UDP_PORT));
            Console.WriteLine($"[UDP] 포트 {UDP_PORT} 대기 중...");

            _ = ReceiveLoopAsync();
        }

        // 보내고 끝 (UDP라 실패해도 다음 틱에 또 보냄)
        public void Send(EndPoint target, string message)
        {
            byte[] data = Encoding.UTF8.GetBytes(message);
            try
            {
                _socket.SendTo(data, target);
            }
            catch (SocketException) { }
        }

        private async Task ReceiveLoopAsync()
        {
            byte[] buffer = new byte[BUFFER_SIZE];
            EndPoint any = new IPEndPoint(IPAddress.Any, 0);

            while (true)
            {
                try
                {
                    SocketReceiveFromResult result = await _socket.ReceiveFromAsync(
                        new ArraySegment<byte>(buffer), SocketFlags.None, any);

                    string message = Encoding.UTF8.GetString(buffer, 0, result.ReceivedBytes);
                    Handle(message, (IPEndPoint)result.RemoteEndPoint);
                }
                catch (SocketException)
                {
                    // 윈도우: 이미 꺼진 클라에 보냈으면 다음 받기에서 예외가 남. 무시하고 계속 받음
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[오류] UDP : {ex.Message}");
                }
            }
        }

        private void Handle(string message, IPEndPoint from)
        {
            // 1. 형식: 종류|id|...
            string[] parts = message.Split('|');
            if (parts.Length < 2 || !int.TryParse(parts[1], out int id)) return;

            // 2. 보낸 사람: 접속해 있고 방에 있어야 함
            ClientSession? session = GameServer.Instance.FindSession(id);
            if (session == null || session.Room == null) return;

            // 3. 출처: TCP로 접속한 IP와 같아야 함 (남의 번호로 보내기 방지)
            if (!from.Address.Equals(session.RemoteIp)) return;

            // 검사를 통과한 UDP도 "살아 있음"으로 셈 (판 중에는 TCP를 거의 안 보냄)
            session.Touch();

            switch (parts[0])
            {
                case UdpPacket.HELLO:
                    if (!from.Equals(session.UdpEndPoint))
                    {
                        session.UdpEndPoint = from;
                        Console.WriteLine($"[UDP] 세션 {id} ({session.Nickname}) 주소 등록 : {from}");
                    }
                    break;

                case UdpPacket.MOVE:
                    HandleMove(session, parts, from);
                    break;
            }
        }

        // MOVE|id|seq|dx|dy
        private void HandleMove(ClientSession session, string[] parts, IPEndPoint from)
        {
            if (parts.Length < 5) return;
            if (!int.TryParse(parts[2], out int seq)) return;
            if (!int.TryParse(parts[3], out int dx) || !int.TryParse(parts[4], out int dy)) return;

            // 등록된 주소에서 온 것만 (HELLO가 먼저)
            if (!from.Equals(session.UdpEndPoint)) return;

            // 거리: 한 번에 한 칸까지만
            if (Math.Abs(dx) > 1 || Math.Abs(dy) > 1) return;

            session.MoveQueue.Enqueue(new MoveInput { Seq = seq, Dx = dx, Dy = dy });

            // 너무 쌓이면 옛것부터 버림
            while (session.MoveQueue.Count > MAX_PENDING)
            {
                session.MoveQueue.TryDequeue(out _);
            }
        }
    }
}