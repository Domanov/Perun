using System.Threading;
using Comfort.Common;
using EFT;
using Perun.Client.Arsenal;
using Perun.Client.Units;

namespace Perun.Client.Mode;

internal static class RaidScope
{
    private static GameWorld _world;
    private static CancellationTokenSource _source = new();

    public static CancellationToken Token => _source.Token;

    public static int Generation { get; private set; }

    public static void Tick()
    {
        GameWorld world = Singleton<GameWorld>.Instantiated ? Singleton<GameWorld>.Instance : null;
        if (ReferenceEquals(world, _world))
        {
            return;
        }
        _world = world;
        Generation++;
        _source.Cancel();
        _source.Dispose();
        _source = new CancellationTokenSource();
        SpawnService.EndRaid(world);
        ArsenalCrate.Forget();
    }
}
