using System;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace FishGame.Server
{
    // 접속한 사람 1명 담당
    // 흐름: RunAsync에서 패킷 받기 반복 -> HandlePacketAsync로 종류별 처리 -> 끊기면 Disconnect
    public class ClientSession
    {
        public int Id { get; }

        private readonly Socket _socket;
        private int _closed = 0;   // 1이면 이미 끊음

        public ClientSession(int id, Socket socket)
        {
            Id = id;
            _socket = socket;
        }

        public async Task RunAsync()
        {
            try
            {
                while (true)
                {
                    string? json = await PacketHelper.ReceiveAsync(_socket);
                    if (json == null) break;   // 상대가 끊었거나 이상한 패킷

                    await HandlePacketAsync(json);
                }
            }
            catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset)
            {
                // 클라 창을 그냥 닫는 등 갑자기 끊긴 경우. 정상 퇴장으로 봄
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[오류] 세션 {Id} : {ex.Message}");
            }
            finally
            {
                Disconnect();
            }
        }

        private async Task HandlePacketAsync(string json)
        {
            // Type만 먼저 읽기. JSON이 깨졌거나 Type이 없으면 무시
            PacketBase? head;
            try
            {
                head = JsonConvert.DeserializeObject<PacketBase>(json);
            }
            catch (JsonException)
            {
                Console.WriteLine($"[경고] 세션 {Id} : JSON 형식 오류");
                return;
            }

            int type = head?.Type ?? 0;

            switch (type)
            {
                // 다음 단계부터 여기에 패킷별 처리 추가

                default:
                    Console.WriteLine($"[수신] 세션 {Id} : Type {type} (아직 처리 안 함)");
                    break;
            }

            await Task.CompletedTask;
        }

        public async Task SendAsync(object packet)
        {
            if (_closed == 1) return;

            try
            {
                await PacketHelper.SendAsync(_socket, packet);
            }
            catch
            {
                Disconnect();
            }
        }

        public void Disconnect()
        {
            // 여러 곳에서 동시에 불려도 한 번만 실행
            if (Interlocked.Exchange(ref _closed, 1) == 1) return;

            try
            {
                _socket.Shutdown(SocketShutdown.Both);
            }
            catch { }   // 이미 끊긴 소켓이면 예외가 나는데 무시
            _socket.Close();

            GameServer.Instance.RemoveSession(Id);
            Console.WriteLine($"[퇴장] 세션 {Id} | 현재 {GameServer.Instance.SessionCount}명");
        }
    }
}