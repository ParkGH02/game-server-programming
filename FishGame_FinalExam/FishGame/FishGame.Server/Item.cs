namespace FishGame.Server
{
    // 맵 위 아이템 하나 (GameLoop 틱 스레드만 씀)
    public class Item
    {
        public int Id { get; }
        public int X { get; }
        public int Y { get; }

        public Item(int id, int x, int y)
        {
            Id = id;
            X = x;
            Y = y;
        }
    }
}