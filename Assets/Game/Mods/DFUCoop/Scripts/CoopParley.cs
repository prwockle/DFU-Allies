using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;
using DaggerfallConnect;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;
using DaggerfallWorkshop.Game.Formulas;
using DaggerfallWorkshop.Game.Items;
using DaggerfallWorkshop.Game.MagicAndEffects;
using DaggerfallWorkshop.Game.Questing;
using DaggerfallWorkshop.Game.UserInterface;
using DaggerfallWorkshop.Game.UserInterfaceWindows;
using DaggerfallWorkshop.Utility;

namespace CoopMod
{
    // Parley: some creatures approach on first sight and make demands before deciding to fight
    // (modelled on Shin Megami Tensei demon negotiation).
    //
    // Creature flies/walks up and opens a dialogue: description, greeting, demand. Options:
    //  - GIVE: offer gold or an item. Wrong item: it says so and waits. Some gold = neutral (leaves the
    //    player alone); lots of gold or a gem = won over, will follow if asked (Language Skills Overhaul party).
    //  - REFUSE: fight.
    //  - CHARM: one free attempt in its own tongue. Success or offence.
    //
    // Creatures and lines: table below. Negotiates once; quest-placed ones and ones met by a familiar behave
    // normally. In co-op it talks to the player whose game runs it (the one it'd fight); others see it hold
    // back, then calm or attack.
    public static class CoopParley
    {
        public class Creature
        {
            public MobileTypes Type;
            public string Narration;        // description as it approaches
            public string Greeting;         // greeting ({race} = player's race)
            public string Proposition;      // demand
            public DFCareer.Skills Tongue;  // language CHARM uses
            public bool LikesGold = true;
            public bool LikesGems = true;
            public int GoldToWinOver = 100; // this much or more = won over; less = neutral

            public string Accepted = "Most generous. You will pass through unhindered by me.";
            public string WonOver = "Should you have need of a companion, you have only to ask.";
            public string NotWanted = "That is not what I desire. Try again, {race}.";
            public string Charmed = "I see you and I are of a similar mind.";
            public string CharmGift;        // narration after a successful charm (null = none)
            public bool CharmGiftFly;       // ...plus a short Levitate on the player
            public string Offended = "Ah, but you have offended me.";
        }

        public static readonly Creature[] Creatures =
        {
            new Creature
            {
                Type = MobileTypes.Imp,
                Narration = "You see a green imp flapping its wings to stay mid-air. Its shrill, squeaky voice comes out as it flies over to you.",
                Greeting = "Hail, {race}. I mean not to harm you if you mean not to harm me. We can be of use to one another, yes?",
                Proposition = "You give me something glittering so I forget you, yes?",
                Tongue = DFCareer.Skills.Impish,
                CharmGift = "The imp cast a spell on you. You feel light as a feather.",
                CharmGiftFly = true,
            },
        };

        public static Creature Find(int mobileId)
        {
            foreach (Creature creature in Creatures)
            {
                if ((int)creature.Type == mobileId)
                    return creature;
            }
            return null;
        }

        // Disabled for now; true re-enables.
        public static bool Enabled = false;

        [RuntimeInitializeOnLoadMethod]
        static void Hook()
        {
            EnemySenses.CoopOnFirstEncounter = OnFirstEncounter;
        }

        // From EnemySenses, first time an enemy notices the player
        static bool OnFirstEncounter(EnemySenses senses)
        {
            if (!Enabled || senses == null || CoopFamiliar.Active || CoopSpawnRedirect.InPurgatory)
                return false;

            EnemyMotor motor = senses.GetComponent<EnemyMotor>();
            DaggerfallEntityBehaviour behaviour = senses.GetComponent<DaggerfallEntityBehaviour>();
            EnemyEntity entity = behaviour != null ? behaviour.Entity as EnemyEntity : null;
            if (motor == null || entity == null || motor.CoopPuppet || !motor.IsHostile || entity.CurrentHealth <= 0)
                return false;
            if (senses.GetComponent<QuestResourceBehaviour>() != null || senses.GetComponent<CoopParleyCreature>() != null)
                return false;

            Creature creature = Find(entity.MobileEnemy.ID);
            if (creature == null)
                return false;

            senses.gameObject.AddComponent<CoopParleyCreature>().Begin(creature);
            return true;
        }

        // Creature facing the player, idle (or move if no idle - a hovering imp): mod-replaced frames if any,
        // else stock
        static readonly Dictionary<long, Texture2D[]> idleFrames = new Dictionary<long, Texture2D[]>();

        public static Texture2D[] FrontIdleFrames(DaggerfallEntityBehaviour behaviour)
        {
            DaggerfallEnemy enemy = behaviour != null ? behaviour.GetComponent<DaggerfallEnemy>() : null;
            if (enemy == null || enemy.MobileUnit == null)
                return null;

            MobileEnemy mobile = enemy.MobileUnit.Enemy;
            int archive = mobile.Gender == MobileGender.Female && mobile.FemaleTexture > 0 ? mobile.FemaleTexture : mobile.MaleTexture;
            int record = mobile.HasIdle ? EnemyBasics.IdleAnims[0].Record : EnemyBasics.MoveAnims[0].Record;
            long key = ((long)archive << 16) | (uint)record;

            Texture2D[] frames;
            if (idleFrames.TryGetValue(key, out frames))
                return frames;

            frames = CoopSkins.ImportedFrames(archive, record, 32) ?? ClassicFrames(archive, record);
            idleFrames[key] = frames;
            return frames;
        }

        static Texture2D[] ClassicFrames(int archive, int record)
        {
            DaggerfallConnect.Arena2.TextureFile file = new DaggerfallConnect.Arena2.TextureFile();
            string path = System.IO.Path.Combine(DaggerfallUnity.Instance.Arena2Path, DaggerfallConnect.Arena2.TextureFile.IndexToFileName(archive));
            if (!file.Load(path, DaggerfallConnect.FileUsage.UseMemory, true) || record >= file.RecordCount)
                return null;

            int count = Mathf.Max(1, file.GetFrameCount(record));
            Texture2D[] frames = new Texture2D[count];
            for (int frame = 0; frame < count; frame++)
            {
                DaggerfallConnect.Utility.DFSize size;
                Color32[] colours = file.GetColor32(record, frame, 0, 0, out size);
                Texture2D texture = new Texture2D(size.Width, size.Height, TextureFormat.ARGB32, false);
                texture.SetPixels32(colours);
                texture.Apply(false);
                texture.filterMode = FilterMode.Point;
                frames[frame] = texture;
            }
            return frames;
        }

        public static string RaceName()
        {
            PlayerEntity player = GameManager.HasInstance ? GameManager.Instance.PlayerEntity : null;
            string race = player != null && player.RaceTemplate != null ? player.RaceTemplate.Name : null;
            return string.IsNullOrEmpty(race) ? "traveller" : race;
        }

        public static string Fill(string text)
        {
            return (text ?? "").Replace("{race}", RaceName());
        }

        // ---- Language Skills Overhaul: taking a won-over creature into the party ----

        const string lsoModType = "Assets.Scripts.Game.MacadaynuMods.LanguageSkillsOverhaulMod";
        const string lsoHistoryType = "Assets.Scripts.MacadaynuMods.ConversationHistory";
        const int lsoPartyLimit = 3;

        static bool lsoLooked;
        static Type lsoMod, lsoHistory;

        static bool FindLso()
        {
            if (!lsoLooked)
            {
                lsoLooked = true;
                foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
                {
                    lsoMod = lsoMod ?? assembly.GetType(lsoModType, false);
                    lsoHistory = lsoHistory ?? assembly.GetType(lsoHistoryType, false);
                }
            }
            return lsoMod != null && lsoHistory != null;
        }

        public static bool CanJoinParty
        {
            get
            {
                if (!FindLso())
                    return false;
                System.Collections.IList followers = Static("enemyFollowers") as System.Collections.IList;
                return followers == null || followers.Count < lsoPartyLimit;
            }
        }

        static object Static(string field)
        {
            FieldInfo info = lsoMod.GetField(field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            return info != null ? info.GetValue(null) : null;
        }

        static void SetStatic(string field, object value)
        {
            FieldInfo info = lsoMod.GetField(field, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
            if (info != null)
                info.SetValue(null, value);
        }

        static void SetProperty(object target, string name, object value)
        {
            PropertyInfo info = target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
            if (info != null && info.CanWrite)
                info.SetValue(target, value, null);
        }

        // Same as the mod's "Follow Me" after a creature agrees (no further questions)
        public static bool JoinParty(DaggerfallEntityBehaviour behaviour)
        {
            if (behaviour == null || !CanJoinParty)
                return false;
            try
            {
                UnityEngine.Object mod = UnityEngine.Object.FindObjectOfType(lsoMod);
                if (mod == null)
                    return false;

                Component history = behaviour.GetComponent(lsoHistory);
                if (history == null)
                {
                    history = behaviour.gameObject.AddComponent(lsoHistory);
                    DaggerfallEnemy enemy = behaviour.GetComponent<DaggerfallEnemy>();
                    if (enemy != null)
                        SetProperty(history, "LoadID", enemy.LoadID);
                    SetProperty(history, "CurrentPlayerLevel", GameManager.Instance.PlayerEntity.Level);
                    SetProperty(history, "CurrentLevel", behaviour.Entity.Level);
                }

                SetStatic("lastEnemyClicked", behaviour);
                SetStatic("lastConversationHistoryClicked", history);
                MethodInfo followMe = lsoMod.GetMethod("FollowMe", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
                if (followMe == null)
                    return false;
                followMe.Invoke(mod, null);
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning("[CoopParley] Could not add the creature to Language Skills Overhaul's party: " + e);
                return false;
            }
        }

        // Short Levitate given by a charmed creature
        public static void CastFly(DaggerfallEntityBehaviour caster)
        {
            EntityEffectManager effects = GameManager.Instance.PlayerEffectManager;
            if (effects == null)
                return;
            EffectSettings settings = new EffectSettings { DurationBase = 5, DurationPlus = 0, DurationPerLevel = 1 };
            EffectBundleSettings spell = new EffectBundleSettings
            {
                Version = EntityEffectBroker.CurrentSpellVersion,
                BundleType = BundleTypes.Spell,
                TargetType = TargetTypes.CasterOnly,
                ElementType = ElementTypes.Magic,
                Name = "Feather-light",
                IconIndex = 12,
                Icon = new SpellIcon { index = 12 },
                Effects = new[] { new EffectEntry(DaggerfallWorkshop.Game.MagicAndEffects.MagicEffects.Levitate.EffectKey, settings) },
            };
            effects.AssignBundle(new EntityEffectBundle(spell, caster), AssignBundleFlags.BypassSavingThrows | AssignBundleFlags.BypassChance);
        }
    }

    // Creature that chose to talk: approaches, then the dialogue opens
    public class CoopParleyCreature : MonoBehaviour
    {
        const float talkDistance = 2.4f;
        const float approachSeconds = 8f;
        const float giveUpDistance = 30f;
        const float approachSpeed = 4f;

        // One conversation at a time; others hover and wait
        static CoopParleyCreature talking;

        public CoopParley.Creature Creature { get; private set; }
        public DaggerfallEntityBehaviour Behaviour { get; private set; }

        EnemyMotor motor;
        CharacterController controller;
        MobileUnit mobile;
        float approachEnds;
        int healthAtStart;
        bool done;

        public void Begin(CoopParley.Creature creature)
        {
            Creature = creature;
            motor = GetComponent<EnemyMotor>();
            controller = GetComponent<CharacterController>();
            Behaviour = GetComponent<DaggerfallEntityBehaviour>();
            DaggerfallEnemy enemy = GetComponent<DaggerfallEnemy>();
            mobile = enemy != null ? enemy.MobileUnit : null;

            // Holds off while talking (other players see it hold off too)
            motor.IsHostile = false;
            approachEnds = Time.time + approachSeconds;
            healthAtStart = Behaviour.Entity.CurrentHealth;
        }

        void Update()
        {
            if (done || Creature == null)
                return;
            if (Behaviour == null || Behaviour.Entity == null || Behaviour.Entity.CurrentHealth <= 0)
            {
                Finish();
                return;
            }

            // Hit before speaking: no talking
            if (Behaviour.Entity.CurrentHealth < healthAtStart)
            {
                Fight();
                return;
            }

            GameObject player = GameManager.Instance.PlayerObject;
            Vector3 toPlayer = player.transform.position - transform.position;
            float distance = toPlayer.magnitude;
            if (distance > giveUpDistance)
            {
                Fight();
                return;
            }

            if (distance > talkDistance && Time.time < approachEnds)
            {
                Approach(toPlayer, distance);
                return;
            }

            Face(toPlayer);
            if (mobile != null && mobile.EnemyState == MobileStates.Move)
                mobile.ChangeEnemyState(MobileStates.Idle);

            // Its turn, and the player is free
            if (talking != null && talking != this)
                return;
            if (!(DaggerfallUI.UIManager.TopWindow is DaggerfallHUD) || GameManager.IsGamePaused)
                return;

            talking = this;
            DaggerfallUI.UIManager.PushWindow(new CoopParleyWindow(DaggerfallUI.UIManager, this));
            enabled = false;    // window takes over
        }

        void Approach(Vector3 toPlayer, float distance)
        {
            // Fliers come to eye level; walkers stay grounded
            Vector3 way = toPlayer / distance;
            bool flies = mobile && (mobile.Enemy.Behaviour == MobileBehaviour.Flying || mobile.Enemy.Behaviour == MobileBehaviour.Spectral);
            if (!flies)
                way.y = 0f;
            Face(toPlayer);
            if (mobile != null && mobile.EnemyState != MobileStates.Move)
                mobile.ChangeEnemyState(MobileStates.Move);
            if (controller != null && controller.enabled)
                controller.Move(way * approachSpeed * Time.deltaTime);
        }

        void Face(Vector3 toPlayer)
        {
            toPlayer.y = 0f;
            if (toPlayer.sqrMagnitude > 0.01f)
                transform.rotation = Quaternion.RotateTowards(transform.rotation, Quaternion.LookRotation(toPlayer), 360f * Time.deltaTime);
        }

        // ---- outcomes (from the window) ----

        public void Fight()
        {
            if (motor != null)
                motor.IsHostile = true;
            Finish();
        }

        // Neutral: leaves the player alone. Won over: calm, and willing to follow.
        public void Calm(bool wonOver)
        {
            if (motor != null)
                motor.IsHostile = false;
            string name = TextManager.Instance.GetLocalizedEnemyName((int)Creature.Type);
            if (EnemySenses.CoopOnPacified != null)
                EnemySenses.CoopOnPacified(name);
            Finish();
        }

        void Finish()
        {
            done = true;
            enabled = false;
            if (talking == this)
                talking = null;
        }

        void OnDestroy()
        {
            if (talking == this)
                talking = null;
        }
    }

    // The conversation window
    public class CoopParleyWindow : DaggerfallPopupWindow
    {
        // 320 x 200 layout: creature large at the top, face to face; text box below; world visible around
        const float boxX = 10f, boxWidth = 300f;
        const float portraitMaxHeight = 86f, portraitMaxWidth = 160f;
        const int wrapAt = 56;
        const float lineHeight = 8f;
        const float buttonHeight = 15f;
        const float idleFramesPerSecond = 5f;

        enum Outcome { None, Fight, Neutral, WonOver }

        readonly CoopParleyCreature creature;
        readonly CoopParley.Creature data;
        Panel portraitPanel = new Panel();
        Panel nameTag = new Panel();
        Panel textBox = new Panel();
        Panel buttonRow = new Panel();
        Texture2D[] frames;
        Outcome outcome = Outcome.None;
        bool charmTried;

        public CoopParleyWindow(IUserInterfaceManager uiManager, CoopParleyCreature creature)
            : base(uiManager)
        {
            this.creature = creature;
            data = creature.Creature;
        }

        protected override void Setup()
        {
            frames = CoopParley.FrontIdleFrames(creature.Behaviour);
            portraitPanel.BackgroundTextureLayout = BackgroundLayout.ScaleToFit;
            NativePanel.Components.Add(portraitPanel);

            Color edge = new Color(0.55f, 0.3f, 0.75f, 1f);
            textBox.BackgroundColor = new Color(0.05f, 0.04f, 0.07f, 0.88f);
            textBox.Outline.Enabled = true;
            textBox.Outline.Color = edge;
            NativePanel.Components.Add(textBox);

            // Speaker name tab, top right of the box
            nameTag.BackgroundColor = new Color(0f, 0f, 0f, 0.92f);
            nameTag.Outline.Enabled = true;
            nameTag.Outline.Color = edge;
            TextLabel name = new TextLabel();
            name.Text = TextManager.Instance.GetLocalizedEnemyName((int)data.Type);
            name.HorizontalAlignment = HorizontalAlignment.Center;
            name.VerticalAlignment = VerticalAlignment.Middle;
            nameTag.Components.Add(name);
            NativePanel.Components.Add(nameTag);

            NativePanel.Components.Add(buttonRow);
            ShowGreeting();
        }

        public override void Update()
        {
            base.Update();
            if (frames != null && frames.Length > 0)
                portraitPanel.BackgroundTexture = frames[(int)(Time.unscaledTime * idleFramesPerSecond) % frames.Length];
        }

        // ---- stages ----

        void ShowGreeting()
        {
            Page(new[] { data.Narration, Quote(data.Greeting) });
            AddButtons(new[] { "CONTINUE" }, i => ShowProposition());
        }

        void ShowProposition(string answer = null)
        {
            List<string> lines = new List<string>();
            if (answer != null)
                lines.Add(Quote(answer));
            lines.Add(Quote(data.Proposition));
            Page(lines.ToArray());
            AddButtons(new[] { "GIVE", "REFUSE", charmTried ? null : "CHARM" }, i =>
            {
                if (i == 0)
                    Give();
                else if (i == 1)
                    End(Outcome.Fight);
                else
                    Charm();
            });
        }

        void ShowResult(Outcome result, params string[] lines)
        {
            outcome = result;
            Page(lines);
            bool offerParty = result == Outcome.WonOver && CoopParley.CanJoinParty;
            if (offerParty)
            {
                AddButtons(new[] { "FOLLOW ME", "GO IN PEACE" }, i =>
                {
                    if (i == 0 && !CoopParley.JoinParty(creature.Behaviour))
                        DaggerfallUI.AddHUDText("It cannot follow you now.");
                    CloseWindow();
                });
            }
            else
            {
                AddButtons(new[] { "CLOSE" }, i => CloseWindow());
            }
        }

        // ---- GIVE ----

        void Give()
        {
            PlayerEntity player = GameManager.Instance.PlayerEntity;
            List<DaggerfallUnityItem> items = new List<DaggerfallUnityItem>();
            DaggerfallListPickerWindow picker = new DaggerfallListPickerWindow(uiManager, this);
            picker.ListBox.AddItem("Gold (you have " + player.GoldPieces + ")");
            for (int i = 0; i < player.Items.Count; i++)
            {
                DaggerfallUnityItem item = player.Items.GetItem(i);
                if (item == null || item.IsEquipped || item.IsQuestItem)
                    continue;
                items.Add(item);
                picker.ListBox.AddItem(item.stackCount > 1 ? item.LongName + " (" + item.stackCount + ")" : item.LongName);
            }

            picker.OnItemPicked += (index, text) =>
            {
                picker.CloseWindow();
                if (index == 0)
                    AskGold();
                else if (index - 1 < items.Count)
                    OfferItem(items[index - 1]);
            };
            uiManager.PushWindow(picker);
        }

        void AskGold()
        {
            DaggerfallInputMessageBox ask = new DaggerfallInputMessageBox(uiManager, this);
            ask.SetTextBoxLabel("How much gold? ");
            ask.TextBox.Numeric = true;
            ask.TextBox.MaxCharacters = 9;
            ask.OnGotUserInput += (sender, input) =>
            {
                int amount;
                int.TryParse(input, out amount);
                OfferGold(amount);
            };
            ask.Show();
        }

        void OfferGold(int amount)
        {
            PlayerEntity player = GameManager.Instance.PlayerEntity;
            if (!data.LikesGold || amount <= 0 || amount > player.GoldPieces)
            {
                ShowProposition(CoopParley.Fill(data.NotWanted));
                return;
            }

            player.DeductGoldAmount(amount);
            if (amount >= data.GoldToWinOver)
                ShowResult(Outcome.WonOver, Quote(data.Accepted), Quote(data.WonOver));
            else
                ShowResult(Outcome.Neutral, Quote(data.Accepted));
        }

        void OfferItem(DaggerfallUnityItem item)
        {
            if (!data.LikesGems || item.ItemGroup != ItemGroups.Gems)
            {
                ShowProposition(CoopParley.Fill(data.NotWanted));
                return;
            }

            GameManager.Instance.PlayerEntity.Items.RemoveOne(item);
            ShowResult(Outcome.WonOver, Quote(data.Accepted), Quote(data.WonOver));
        }

        // ---- CHARM ----

        void Charm()
        {
            charmTried = true;
            PlayerEntity player = GameManager.Instance.PlayerEntity;
            bool success = FormulaHelper.CalculateEnemyPacification(player, data.Tongue);
            player.TallySkill(data.Tongue, (short)(success ? 3 : 1));

            if (!success)
            {
                ShowResult(Outcome.Fight, Quote(data.Offended));
                return;
            }

            if (data.CharmGiftFly)
                CoopParley.CastFly(creature.Behaviour);
            if (string.IsNullOrEmpty(data.CharmGift))
                ShowResult(Outcome.WonOver, Quote(data.Charmed));
            else
                ShowResult(Outcome.WonOver, Quote(data.Charmed), CoopParley.Fill(data.CharmGift));
        }

        // ---- the window's end decides the creature's mind ----

        void End(Outcome result)
        {
            outcome = result;
            CloseWindow();
        }

        public override void OnPop()
        {
            base.OnPop();
            if (creature == null)
                return;
            // Walked away / window closed before a deal: counts as refusal
            if (outcome == Outcome.Neutral || outcome == Outcome.WonOver)
                creature.Calm(outcome == Outcome.WonOver);
            else
                creature.Fight();
        }

        // ---- layout ----

        static string Quote(string text)
        {
            return "\"" + CoopParley.Fill(text) + "\"";
        }

        readonly List<TextLabel> textLines = new List<TextLabel>();
        float buttonsReadyAt;

        // Text box sized to its text, above the bottom buttons; creature fills the space above
        void Page(string[] paragraphs)
        {
            foreach (TextLabel old in textLines)
                textBox.Components.Remove(old);
            textLines.Clear();

            List<string> lines = new List<string>();
            foreach (string paragraph in paragraphs)
            {
                if (string.IsNullOrEmpty(paragraph))
                    continue;
                if (lines.Count > 0)
                    lines.Add("");
                Wrap(CoopParley.Fill(paragraph), lines);
            }

            float y = 6f;
            foreach (string line in lines)
            {
                TextLabel label = new TextLabel();
                label.Text = line;
                label.Position = new Vector2(8, y);
                textBox.Components.Add(label);
                textLines.Add(label);
                y += lineHeight;
            }

            float boxHeight = Mathf.Max(30f, y + 5f);
            float buttonsTop = 200f - 6f - buttonHeight;
            float boxTop = Mathf.Min(102f, buttonsTop - 5f - boxHeight);
            textBox.Position = new Vector2(boxX, boxTop);
            textBox.Size = new Vector2(boxWidth, boxHeight);
            buttonRow.Position = new Vector2(boxX, buttonsTop);
            buttonRow.Size = new Vector2(boxWidth, buttonHeight);

            nameTag.Size = new Vector2(80f, 11f);
            nameTag.Position = new Vector2(boxX + boxWidth - 90f, boxTop - 10f);

            // Creature as tall as the space above the box allows, centred
            float room = Mathf.Min(portraitMaxHeight, boxTop - 14f);
            float aspect = 1f;
            if (frames != null && frames.Length > 0 && frames[0] != null && frames[0].height > 0)
                aspect = frames[0].width / (float)frames[0].height;
            float height = room, width = Mathf.Min(portraitMaxWidth, height * aspect);
            height = width / aspect;
            portraitPanel.Size = new Vector2(width, height);
            portraitPanel.Position = new Vector2((320f - width) / 2f, boxTop - 12f - height);
        }

        // Buttons in a row under the text; null label = no button
        void AddButtons(string[] labels, Action<int> clicked)
        {
            List<int> shown = new List<int>();
            for (int i = 0; i < labels.Length; i++)
            {
                if (labels[i] != null)
                    shown.Add(i);
            }

            // The click that opened these buttons can still land on whichever new button is under the pointer
            // (CONTINUE -> REFUSE in the same spot): short delay before they respond
            buttonRow.Components.Clear();
            buttonsReadyAt = Time.unscaledTime + 0.35f;
            const float buttonWidth = 80f, gap = 12f;
            float total = shown.Count * buttonWidth + (shown.Count - 1) * gap;
            float x = (boxWidth - total) / 2f;
            foreach (int index in shown)
            {
                Button button = CoopUi.AddButton(new Rect(x, 0, buttonWidth, buttonHeight), buttonRow);
                button.Outline.Enabled = true;
                button.Outline.Color = new Color(0.55f, 0.3f, 0.75f, 1f);
                button.Label.Text = labels[index];
                button.BackgroundColor = labels[index] == "REFUSE" ? new Color(0.35f, 0.15f, 0.15f, 1f)
                    : labels[index] == "CHARM" ? new Color(0.3f, 0.2f, 0.4f, 1f)
                    : new Color(0.2f, 0.25f, 0.4f, 1f);
                int captured = index;
                button.OnMouseClick += (s, p) =>
                {
                    if (Time.unscaledTime < buttonsReadyAt)
                        return;
                    buttonsReadyAt = Time.unscaledTime + 0.35f;     // nor twice in quick succession
                    DaggerfallUI.Instance.PlayOneShot(SoundClips.ButtonClick);
                    clicked(captured);
                };
                x += buttonWidth + gap;
            }
        }

        static void Wrap(string text, List<string> lines)
        {
            string line = "";
            foreach (string word in text.Split(' '))
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > wrapAt)
                {
                    lines.Add(line);
                    line = word;
                }
                else
                {
                    line = line.Length > 0 ? line + " " + word : word;
                }
            }
            if (line.Length > 0)
                lines.Add(line);
        }
    }
}
