using LumaLens.Core;
using Xunit;

namespace LumaLens.Tests
{
    public sealed class MemberAccessTests
    {
        [Fact]
        public void MissingOrChangedGameMembersFailDiscovery()
        {
            Assert.Null(MemberAccess.Field(typeof(CameraDouble), "m_removed", typeof(float)));
            Assert.Null(MemberAccess.Field(typeof(CameraDouble), "m_distance", typeof(double)));
            Assert.Null(MemberAccess.Getter(typeof(CameraDouble), "Pitch", typeof(string)));
            Assert.Null(MemberAccess.Getter(typeof(CameraDouble), "Item", typeof(float)));
            Assert.Null(MemberAccess.Method(typeof(CameraDouble), "DoControl", typeof(void), typeof(float), typeof(float)));
            Assert.NotNull(MemberAccess.Method(typeof(CameraDouble), "DoControl", typeof(void),
                typeof(float), typeof(float), typeof(bool)));
        }

        [Fact]
        public void DelegatesReadAndWriteExactDiscoveredPrivateMembers()
        {
            var camera = new CameraDouble();
            var field = MemberAccess.Field(typeof(CameraDouble), "m_distance", typeof(float))!;
            var read = MemberAccess.Read<float>(field);
            var write = MemberAccess.Write<float>(field);
            Assert.Equal(8f, read(camera));
            write(camera, 5f);
            Assert.Equal(5f, MemberAccess.Read<float>(MemberAccess.Getter(typeof(CameraDouble), "Pitch")!)(camera));
        }

        [Fact]
        public void CachedAccessWorksWithAValueTypeCollectionOfDeviceReferences()
        {
            var paired = new MemberAccess.ReadOnlyItems(MemberAccess.Getter(typeof(PlayerDouble), "Devices")!);
            var player = new PlayerDouble();
            Assert.Equal(2, paired.Count(player));
            Assert.Same(player.Devices[1], paired.At(player, 1));
        }

        private sealed class CameraDouble
        {
            private float m_distance = 8f;
            public float Pitch => m_distance;
            public float this[int index] => index;
            private void DoControl(float x, float y, bool device) { }
        }

        private sealed class PlayerDouble
        {
            public DeviceList<object> Devices { get; } = new DeviceList<object>(new[] { new object(), new object() });
        }

        private readonly struct DeviceList<T>
        {
            private readonly T[] _items;
            public DeviceList(T[] items) => _items = items;
            public int Count => _items.Length;
            public T this[int index] => _items[index];
        }
    }
}
