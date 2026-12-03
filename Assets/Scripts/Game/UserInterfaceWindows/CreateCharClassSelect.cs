// Project:         Daggerfall Unity
// Copyright:       Copyright (C) 2009-2023 Daggerfall Workshop
// Web Site:        http://www.dfworkshop.net
// License:         MIT License (http://www.opensource.org/licenses/mit-license.php)
// Source Code:     https://github.com/Interkarma/daggerfall-unity
// Original Author: Gavin Clayton (interkarma@dfworkshop.net)
// Contributors:    
// 
// Notes:
//

using UnityEngine;
using System;
using System.IO;
using System.Collections;
using System.Collections.Generic;
using DaggerfallConnect;
using DaggerfallConnect.Arena2;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.Player;
using DaggerfallWorkshop.Localization;

namespace DaggerfallWorkshop.Game.UserInterfaceWindows
{
    /// <summary>
    /// Implements the select class window.
    /// </summary>
    public class CreateCharClassSelect : DaggerfallListPickerWindow
    {
        const int startClassDescriptionID = 2100;
        const int originalClassCount = 18;     // Co-op: Daggerfall's own

        List<DFCareer> classList = new List<DFCareer>();
        int fileClassCount;     // Co-op: number of classes from the game's own class files
        DFCareer selectedClass;
        int selectedClassIndex = 0;

        public DFCareer SelectedClass
        {
            get { return selectedClass; }
        }

        public CreateCharClassSelect(IUserInterfaceManager uiManager, DaggerfallBaseWindow previous = null)
            : base(uiManager, previous)
        {
        }

        protected override void Setup()
        {
            string careerName;
            base.Setup();

            // Read all CLASS*.CFG files and add to listbox
            string[] files = Directory.GetFiles(DaggerfallUnity.Instance.Arena2Path, "CLASS*.CFG");
            if (files != null && files.Length > 0)
            {
                for (int i = 0; i < files.Length - 1; i++)
                {
                    // Co-op: a class mod's files stay in ARENA2 while the mod isn't installed, and the classes they
                    // add then have no description or background questions (picking one did nothing). Classes past
                    // the original 18 are listed only with their text. (Stop at the first without: the list index
                    // is what finds a class's text.)
                    if (i >= originalClassCount && DaggerfallUnity.Instance.TextProvider.GetRSCTokens(startClassDescriptionID + i) == null)
                        break;

                    ClassFile classFile = new ClassFile(files[i]);
                    classList.Add(classFile.Career);
                    careerName = TextManager.Instance.GetLocalizedText(classFile.Career.Name);
                    // Co-op: class file with no name text (one class mod's file under another's strings): show its raw name
                    if (careerName == "<LocaleText-NotFound>")
                        careerName = classFile.Career.Name;
                    listBox.AddItem(GrammarManager.grammarProcessor.ProcessGrammar(careerName));
                }
            }
            // Co-op: mod classes, after the stock ones (see CoopClasses)
            fileClassCount = classList.Count;
            foreach (DFCareer extra in CoopMod.CoopClasses.ExtraClasses())
            {
                classList.Add(extra);
                listBox.AddItem(extra.Name);
            }

            // Last option is for creating custom classes
            listBox.AddItem(TextManager.Instance.GetLocalizedText("Custom"));

            OnItemPicked += DaggerfallClassSelectWindow_OnItemPicked;
        }

        void DaggerfallClassSelectWindow_OnItemPicked(int index, string className)
        {
            if (index == classList.Count) // "Custom" option selected
            {
                selectedClass = null;
                selectedClassIndex = -1;
                CloseWindow();
            } 
            else 
            {
                selectedClass = classList[index];
                selectedClass.Name = className; // Ensures any localized display names are assigned after selection from list
                selectedClassIndex = index;

                TextFile.Token[] textTokens = index >= fileClassCount
                    ? CoopMod.CoopClasses.Description(selectedClass)
                    : DaggerfallUnity.Instance.TextProvider.GetRSCTokens(startClassDescriptionID + index);
                DaggerfallMessageBox messageBox = new DaggerfallMessageBox(uiManager, this);
                messageBox.SetTextTokens(textTokens);
                messageBox.AddButton(DaggerfallMessageBox.MessageBoxButtons.Yes);
                Button noButton = messageBox.AddButton(DaggerfallMessageBox.MessageBoxButtons.No);
                noButton.ClickSound = DaggerfallUI.Instance.GetAudioClip(SoundClips.ButtonClick);
                messageBox.OnButtonClick += ConfirmClassPopup_OnButtonClick;
                uiManager.PushWindow(messageBox);

                AudioClip clip = DaggerfallUnity.Instance.SoundReader.GetAudioClip(SoundClips.SelectClassDrums);
                DaggerfallUI.Instance.AudioSource.PlayOneShot(clip, DaggerfallUnity.Settings.SoundVolume);
            }
        }

        void ConfirmClassPopup_OnButtonClick(DaggerfallMessageBox sender, DaggerfallMessageBox.MessageBoxButtons messageBoxButton)
        {
            if (messageBoxButton == DaggerfallMessageBox.MessageBoxButtons.Yes)
            {
                sender.CloseWindow();
                CloseWindow();
            }
            else if (messageBoxButton == DaggerfallMessageBox.MessageBoxButtons.No)
            {
                selectedClass = null;
                sender.CancelWindow();
            }
        }

        public int SelectedClassIndex
        {
            get { return selectedClassIndex; }
        }

        public List<DFCareer> ClassList
        {
            get { return classList; }
        }
    }
}