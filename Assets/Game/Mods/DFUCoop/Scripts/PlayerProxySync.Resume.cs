using System.Collections;
using Mirror;
using UnityEngine;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using CoopMod;

// Part of PlayerProxySync: resuming a session from a co-op save (see CoopLoadWindow).
public partial class PlayerProxySync
{
    // Game clock of the co-op save loaded before joining (0 = none). Host's waiting window uses it to show
    // who's ready to resume from the same moment.
    [SyncVar] private long coopSaveSeconds;

    public long CoopSaveSeconds => coopSaveSeconds;

    public void ReportCoopSaveTime(long seconds)
    {
        if (isLocalPlayer)
            CmdSetCoopSaveSeconds(seconds);
    }

    [Command]
    private void CmdSetCoopSaveSeconds(long seconds)
    {
        coopSaveSeconds = seconds;
    }

    // Local player, just after hosting or joining: once menus are clear, continue the resume
    private IEnumerator ResumeWhenReady()
    {
        CoopLoadSession.ReportedSeconds = 0;
        if (!CoopLoadSession.Resuming)
            yield break;

        float waited = 0f;
        while (waited < 20f && !(DaggerfallUI.UIManager.TopWindow is DaggerfallHUD))
        {
            waited += Time.unscaledDeltaTime;
            yield return null;
        }
        yield return null;

        CoopLoadSession.OnSessionStarted(this, isServer);
    }
}
