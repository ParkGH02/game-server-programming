using System;
using System.Threading.Tasks;

namespace FishGame.Server
{
    internal class Program
    {
        static async Task Main(string[] args)
        {
            Console.WriteLine("=== FishGame Server ===");

            var server = new GameServer();
            await server.StartAsync();
        }
    }
}