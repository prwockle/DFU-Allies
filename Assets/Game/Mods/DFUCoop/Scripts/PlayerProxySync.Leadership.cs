using Mirror;
using DaggerfallConnect;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using CoopMod;

// Part of PlayerProxySync: the Leadership each player leads with (0 = not a leader), see CoopLeadership.
public partial class PlayerProxySync
{
    [SyncVar] private int leadership;
    private int sentLeadership = -1;

    public int Leadership => leadership;

    // Local player, with the rest of their status
    private void UpdateLeadershipSync(PlayerEntity player)
    {
        int value = CoopLeadership.Leading(player);
        if (value == sentLeadership)
            return;
        sentLeadership = value;
        CmdSetLeadership(value);
    }

    [Command]
    private void CmdSetLeadership(int value)
    {
        leadership = value;
    }
}
