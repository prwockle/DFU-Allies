// Project:         Daggerfall Unity
// Copyright:       Copyright (C) 2009-2023 Daggerfall Workshop
// Web Site:        http://www.dfworkshop.net
// License:         MIT License (http://www.opensource.org/licenses/mit-license.php)
// Source Code:     https://github.com/Interkarma/daggerfall-unity
// Original Author: Allofich
// Contributors:
//
// Notes:           Co-op simplification: arrest confiscates all gold and releases the player
//                  immediately. No trial, fine/prison calculation or jail time - a group
//                  can't fairly be made to wait out (or bail out) someone else's sentence.
//                  Self-closes from Update(), same pattern as the vanilla "no crime assigned"
//                  early-out.
//

using UnityEngine;
using System;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Utility.AssetInjection;
using DaggerfallConnect.Utility;
using DaggerfallWorkshop.Utility;
using DaggerfallConnect;

namespace DaggerfallWorkshop.Game.UserInterfaceWindows
{
    /// <summary>
    /// Implements popup window for when player is arrested for a crime.
    /// </summary>
    public class DaggerfallCourtWindow : DaggerfallPopupWindow
    {
        protected const string nativeImgName = "CORT01I0.IMG";

        protected Texture2D nativeTexture;
        protected Panel courtPanel = new Panel();
        protected Entity.PlayerEntity playerEntity;
        protected int fine;
        protected bool processed;

        // Kept for compatibility with other vanilla code (e.g. MacroHelper.cs) that reads these off
        // an open court window for message text substitution. Not used by our own simplified flow.
        public int PunishmentType { get { return 2; } }
        public int Fine { get { return fine; } }
        public int DaysInPrison { get { return 0; } }

        public DaggerfallCourtWindow(IUserInterfaceManager uiManager, IUserInterfaceWindow previousWindow = null)
            : base(uiManager, previousWindow)
        {
        }

        protected override void Setup()
        {
            // Load native texture
            nativeTexture = DaggerfallUI.GetTextureFromImg(nativeImgName);
            if (!nativeTexture)
                throw new Exception("DaggerfallCourtWindow: Could not load native texture.");

            // Native court panel
            courtPanel.HorizontalAlignment = HorizontalAlignment.Center;
            courtPanel.Size = TextureReplacement.GetSize(nativeTexture, nativeImgName);
            courtPanel.BackgroundTexture = nativeTexture;
            NativePanel.Components.Add(courtPanel);

            // Cancel any camera recoil
            RaiseOnCourtScreenEvent();

            playerEntity = GameManager.Instance.PlayerEntity;
            AllowCancel = false;
        }

        public override void Update()
        {
            base.Update();

            if (processed)
                return;
            processed = true;

            // Close immediately if no crime assigned to player
            if (playerEntity.CrimeCommitted == Entity.PlayerEntity.Crimes.None)
            {
                CloseWindow();
                return;
            }

            // Confiscate all gold, clear the crime, and release immediately.
            fine = playerEntity.GetGoldAmount();
            playerEntity.DeductGoldAmount(fine);
            playerEntity.CrimeCommitted = Entity.PlayerEntity.Crimes.None;
            playerEntity.FillVitalSigns();

            PositionPlayerAtLocationEntrance();
            GameManager.Instance.ClearEnemies();

            CloseWindow();

            DaggerfallUI.MessageBox("THE GUARDS TOOK YOUR MONEY AND THREW YOU OUT OF TOWN.");
        }

        public override void OnPop()
        {
            GameManager.Instance.PlayerEntity.Arrested = false;
            base.CancelWindow();
        }

        public void PositionPlayerAtLocationEntrance()
        {
            DFPosition mapPixel = GameManager.Instance.PlayerGPS.CurrentMapPixel;
            ContentReader.MapSummary mapSummary;
            if (DaggerfallUnity.Instance.ContentReader.HasLocation(mapPixel.X, mapPixel.Y, out mapSummary))
            {
                StreamingWorld world = GameManager.Instance.StreamingWorld;
                world.TeleportToCoordinates(mapPixel.X, mapPixel.Y, StreamingWorld.RepositionMethods.RandomStartMarker);
            }
        }

        // OnCourtSceen. Used for resetting camera recoil.
        public delegate void OnCourtScreenEventHandler();
        public static event OnCourtScreenEventHandler OnCourtScreen;
        protected virtual void RaiseOnCourtScreenEvent()
        {
            if (OnCourtScreen != null)
                OnCourtScreen();
        }

        // OnEndPrisonTime - kept for compatibility with anything still subscribed; never raised by this
        // simplified flow since there's no prison time to end.
        public delegate void OnEndPrisonTimeEventHandler();
        public static event OnCourtScreenEventHandler OnEndPrisonTime;
    }
}
