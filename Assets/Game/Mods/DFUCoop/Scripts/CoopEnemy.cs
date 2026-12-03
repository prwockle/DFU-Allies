using UnityEngine;
using DaggerfallWorkshop;
using DaggerfallWorkshop.Game;
using DaggerfallWorkshop.Game.Entity;

namespace CoopMod
{
    // On every enemy shared within an area (overview: CoopEnemyNet). Always a full normal DFU enemy;
    // only the driver differs:
    //  - owned:  AI runs here; reports position and actions
    //  - puppet: AI off; follows the owner's reports
    public class CoopEnemy : MonoBehaviour
    {
        // Max drift from the reported position before snapping
        const float SnapDistance = 6f;
        const float FollowSharpness = 12f;
        const float TurnSpeed = 720f;

        const float PositionThreshold = 0.02f;
        const float YawThreshold = 2f;

        public ulong Id { get; private set; }
        public bool IsOwner { get; private set; }
        public bool Pinned { get; private set; }

        // Quest foe: quest and foe (see CoopEnemySync.QuestKeyOf)
        public ulong QuestUid { get; private set; }
        public string FoeSymbol { get; private set; }
        public string QuestKey { get; private set; }
        public float TrackedAt { get; private set; }

        public void SetQuest(ulong questUid, string foeSymbol, string questKey)
        {
            QuestUid = questUid;
            FoeSymbol = foeSymbol;
            QuestKey = questKey;
        }

        // End already handled; don't report the GameObject's removal again
        public bool Finished { get; set; }

        DaggerfallEntityBehaviour behaviour;
        EnemyMotor motor;
        EnemyAttack attack;
        MobileUnit mobile;

        // Owner side: last reported state
        bool everSent;
        Vector3 sentPosition;
        float sentYaw;
        byte sentState;
        byte sentSeq;
        int sentHealth;
        bool sentHostile;

        // Puppet side: owner's last hostility state. Turns non-hostile here without the owner saying so =
        // this player calmed it (language skill, mod dialogue): tell the owner.
        bool heardHostile = true;
        MobileStates lastFrameState;
        byte seq;

        // Puppet side: last received state
        bool hasTarget;
        Vector3 targetPosition;
        float targetYaw;
        bool heardState;
        MobileStates heardMobileState;
        byte heardSeq;

        public EnemyEntity Entity
        {
            get { return behaviour != null ? behaviour.Entity as EnemyEntity : null; }
        }

        public void Init(ulong id, bool owner, bool pinned)
        {
            Id = id;
            TrackedAt = Time.unscaledTime;
            Pinned = pinned;

            behaviour = GetComponent<DaggerfallEntityBehaviour>();
            motor = GetComponent<EnemyMotor>();
            attack = GetComponent<EnemyAttack>();
            DaggerfallEnemy enemy = GetComponent<DaggerfallEnemy>();
            mobile = enemy != null ? enemy.MobileUnit : null;
            if (mobile != null)
                lastFrameState = mobile.EnemyState;

            SetOwner(owner);
        }

        public void SetOwner(bool owner)
        {
            IsOwner = owner;

            // Puppets keep their senses (so "enemies nearby" still works locally) but never move or deal damage
            if (motor != null)
                motor.CoopPuppet = !owner;
            if (attack != null)
                attack.enabled = owner;

            if (owner)
            {
                hasTarget = false;
                everSent = false;       // broadcast position as soon as we take over
                if (mobile != null)
                    lastFrameState = mobile.EnemyState;
            }
            else
            {
                targetPosition = transform.position;
                targetYaw = transform.eulerAngles.y;
                hasTarget = false;
            }
        }

        // Return the enemy to this game as an ordinary local enemy
        public void Release()
        {
            Finished = true;
            if (motor != null)
                motor.CoopPuppet = false;
            if (attack != null)
                attack.enabled = true;
            Destroy(this);
        }

        void Update()
        {
            if (IsOwner)
            {
                // Count one-shot animation starts so back-to-back attacks aren't seen as one by watchers
                if (mobile != null)
                {
                    MobileStates state = mobile.EnemyState;
                    if (state != lastFrameState)
                    {
                        if (IsOneShot(state))
                            seq++;
                        lastFrameState = state;
                    }
                }
                return;
            }

            // Calmed here, not by the owner: pass it on (once; the owner's word comes back)
            if (heardState && heardHostile && motor != null && !motor.IsHostile && !Finished)
            {
                heardHostile = false;
                if (CoopEnemySync.Instance != null)
                    CoopEnemySync.Instance.SendPacify(Id);
            }

            if (!hasTarget)
                return;

            Vector3 position = transform.position;
            if ((targetPosition - position).sqrMagnitude > SnapDistance * SnapDistance)
                transform.position = targetPosition;
            else
                transform.position = Vector3.Lerp(position, targetPosition, 1f - Mathf.Exp(-FollowSharpness * Time.deltaTime));

            transform.rotation = Quaternion.RotateTowards(
                transform.rotation,
                Quaternion.Euler(0f, targetYaw, 0f),
                TurnSpeed * Time.deltaTime);
        }

        static bool IsOneShot(MobileStates state)
        {
            return state != MobileStates.Move && state != MobileStates.Idle;
        }

        // ------------------------------------------------------------------
        // Owner side
        // ------------------------------------------------------------------

        public EnemyRecord MakeRecord(uint owner)
        {
            EnemyRecord rec = new EnemyRecord();
            rec.Id = Id;
            rec.Owner = owner;
            rec.Pinned = Pinned;
            rec.Position = transform.position;
            rec.Yaw = transform.eulerAngles.y;
            rec.Hostile = motor == null || motor.IsHostile;
            rec.Seq = seq;
            rec.QuestUid = QuestUid;
            rec.FoeSymbol = FoeSymbol ?? "";

            if (mobile != null)
            {
                rec.Type = mobile.Enemy.ID;
                rec.Gender = (byte)mobile.Enemy.Gender;
                rec.State = (byte)mobile.EnemyState;
            }

            EnemyEntity entity = Entity;
            if (entity != null)
            {
                rec.Health = entity.CurrentHealth;
                rec.MaxHealth = entity.MaxHealth;
            }

            return rec;
        }

        // Fill in current state; true if it differs from the last report
        public bool CollectState(out EnemyState state)
        {
            state = new EnemyState();
            state.Id = Id;
            state.Position = transform.position;
            state.Yaw = transform.eulerAngles.y;
            state.State = mobile != null ? (byte)mobile.EnemyState : (byte)MobileStates.Idle;
            state.Seq = seq;
            state.Hostile = motor == null || motor.IsHostile;

            EnemyEntity entity = Entity;
            state.Health = entity != null ? entity.CurrentHealth : 1;

            bool changed = !everSent
                || (state.Position - sentPosition).sqrMagnitude > PositionThreshold * PositionThreshold
                || Mathf.Abs(Mathf.DeltaAngle(state.Yaw, sentYaw)) > YawThreshold
                || state.State != sentState
                || state.Seq != sentSeq
                || state.Health != sentHealth
                || state.Hostile != sentHostile;

            if (changed)
            {
                everSent = true;
                sentPosition = state.Position;
                sentYaw = state.Yaw;
                sentState = state.State;
                sentSeq = state.Seq;
                sentHealth = state.Health;
                sentHostile = state.Hostile;
            }

            return changed;
        }

        // Another player damaged this enemy in their game; apply it here
        public void ApplyRemoteDamage(int amount)
        {
            EnemyEntity entity = Entity;
            if (entity == null || entity.CurrentHealth <= 0 || amount <= 0)
                return;

            // Being attacked ends any truce
            if (motor != null && !motor.IsHostile)
                motor.IsHostile = true;

            entity.DecreaseHealth(amount);

            // Flinch, unless it would cut an attack short
            if (entity.CurrentHealth > 0 && mobile != null && mobile.EnemyState != MobileStates.PrimaryAttack)
                TryChangeState(MobileStates.Hurt);
        }

        // ------------------------------------------------------------------
        // Puppet side
        // ------------------------------------------------------------------

        // Bring a new puppet in line with the roster
        public void ApplyRecord(EnemyRecord rec)
        {
            transform.position = rec.Position;
            transform.rotation = Quaternion.Euler(0f, rec.Yaw, 0f);
            targetPosition = rec.Position;
            targetYaw = rec.Yaw;
            seq = rec.Seq;

            EnemyEntity entity = Entity;
            if (entity != null && rec.MaxHealth > 0)
            {
                entity.MaxHealth = rec.MaxHealth;
                entity.CoopSetHealthSilently(Mathf.Clamp(rec.Health, 1, rec.MaxHealth));
            }

            if (motor != null)
                motor.IsHostile = rec.Hostile;
            heardHostile = rec.Hostile;

            heardState = true;
            heardMobileState = (MobileStates)rec.State;
            heardSeq = rec.Seq;
        }

        // Owner side: another player calmed this enemy
        public void ApplyRemotePacify()
        {
            EnemyEntity entity = Entity;
            if (motor != null && entity != null && entity.CurrentHealth > 0)
                motor.IsHostile = false;
        }

        public void ApplyState(EnemyState state)
        {
            if (IsOwner)
                return;

            targetPosition = state.Position;
            targetYaw = state.Yaw;
            hasTarget = true;

            if (motor != null)
                motor.IsHostile = state.Hostile;
            heardHostile = state.Hostile;

            // Health below 1 only arrives as a death notice
            EnemyEntity entity = Entity;
            if (entity != null)
            {
                int health = Mathf.Clamp(state.Health, 1, Mathf.Max(1, entity.MaxHealth));
                if (entity.CurrentHealth != health)
                    entity.CoopSetHealthSilently(health);
            }

            MobileStates wanted = (MobileStates)state.State;
            if (!heardState)
            {
                heardState = true;
                heardMobileState = wanted;
                heardSeq = state.Seq;
                if (!IsOneShot(wanted))
                    TryChangeState(wanted);
            }
            else if (state.Seq != heardSeq)
            {
                // New one-shot started on the owner: replay from the start even if it's the same one
                heardSeq = state.Seq;
                heardMobileState = wanted;
                if (mobile != null && mobile.EnemyState == wanted)
                    TryChangeState(MobileStates.Idle);
                TryChangeState(wanted);
            }
            else if (wanted != heardMobileState)
            {
                heardMobileState = wanted;
                TryChangeState(wanted);
            }

            // Keep the counter matched so an ownership change continues correctly
            seq = state.Seq;
        }

        // Owner reported it dead. Mirrors DFU's dead enemy (deactivated, not destroyed, so saves record it
        // dead) without local death handling.
        public void DieAsPuppet()
        {
            Finished = true;
            EnemyEntity entity = Entity;
            if (entity != null)
                entity.CoopSetHealthSilently(0);
            gameObject.SetActive(false);
        }

        void TryChangeState(MobileStates state)
        {
            if (mobile == null || !mobile.IsSetup)
                return;

            try
            {
                mobile.ChangeEnemyState(state);
            }
            catch (System.Exception e)
            {
                // Not every enemy has frames for every state
                Debug.LogWarning($"[CoopEnemy] {name} could not play {state}: {e.Message}");
            }
        }

        void OnDestroy()
        {
            if (!Finished && CoopEnemySync.Instance != null)
                CoopEnemySync.Instance.OnEnemyGone(this);
        }
    }
}
