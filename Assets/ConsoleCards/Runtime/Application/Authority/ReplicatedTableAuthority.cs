using System;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.Serialization;
using ConsoleCards.Application.Commands;
using ConsoleCards.Application.UseCases;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Match;
using ConsoleCards.Core.Identifiers;

namespace ConsoleCards.Application.Authority
{
    /// <summary>Where this computer's table stands in online play (MP-2).</summary>
    public enum TableReplicationMode
    {
        /// <summary>Not online: every command goes straight to the local authority, exactly as before.</summary>
        Offline = 0,

        /// <summary>This computer hosts: it puts every command in one order and sends it to the others.</summary>
        Host = 1,

        /// <summary>This computer joined a host.</summary>
        Client = 2,
    }

    /// <summary>What happened to a command that arrived from another computer.</summary>
    public enum ReplayOutcome
    {
        Accepted = 0,
        Rejected = 1,

        /// <summary>This computer made it and already applied it (the host's copy of our own command).</summary>
        AlreadyApplied = 2,

        /// <summary>No handler for its type on this table (another game is on the table here).</summary>
        Unknown = 3,

        /// <summary>It was made for another table (one replaced since); it is left out.</summary>
        OtherTable = 4,
    }

    /// <summary>
    /// MP-2 (doc 10 §4, doc 30 A6): the table's command door, shared by several computers. Every computer runs every
    /// command on its own copy of the table with the same handlers (the local authority inside), so the views follow
    /// remote players' changes exactly as they follow local ones (R2).
    /// <list type="bullet">
    /// <item>A command made on this computer runs at once (no waiting for the network) and, when accepted, is handed
    /// to <see cref="LocalCommandAccepted"/> to be sent. Commands are handed on in the order they began, after the
    /// outermost one has finished, so a follow-up a game makes while a move is being accepted always goes after the
    /// move. The host sends every accepted command, its own and the ones it got, to everyone in one order.</item>
    /// <item>A command from another computer is replayed with <see cref="Replay"/>: its expected revision is set to
    /// this table's, and the command's random numbers and new IDs come from its command ID
    /// (<see cref="CommandScopedIdentitySource"/>, the random source reseeded), so every computer gets the same result.
    /// Commands made while replaying (a game reacting to the change) are not run: the computer that made the change
    /// sends those too.</item>
    /// <item>A command for a player who does not play on this computer is not made here.</item>
    /// </list>
    /// Offline it adds nothing: Submit is the local authority's Submit.
    /// </summary>
    /// <summary>PRIVACY-P6A: takes a command before the door runs it (development private session host only).</summary>
    public interface ITableCommandInterceptor
    {
        /// <summary>True when it took the command (its result is then the command's result); false to let the door run it.</summary>
        bool TrySubmit<TCommand, TResult>(TCommand command, out TResult result) where TCommand : class;
    }

    public sealed class ReplicatedTableAuthority : ITableAuthority
    {
        private readonly LocalTableAuthority inner;
        private readonly Func<MatchState> currentMatch;
        private readonly Action<CommandId> beginCommand;
        private readonly Action endCommand;
        private readonly HashSet<CommandId> appliedHere = new HashSet<CommandId>();
        private readonly Dictionary<Type, FieldInfo> contextFields = new Dictionary<Type, FieldInfo>();
        // Commands made here, in the order they began (null: still running, or not accepted); handed on at depth 0.
        private readonly List<object> outgoing = new List<object>(8);
        private readonly List<int> slots = new List<int>(8);
        // R4 (doc 78): requests a joined computer made inside a command of its own (sent in order with that command).
        private readonly List<bool> outgoingIsRequest = new List<bool>(8);
        // R4: commands this joined computer asked the host for and has no answer to yet, and what to do when the host
        // says no (a piece left where the player dropped it goes back).
        private readonly HashSet<CommandId> requested = new HashSet<CommandId>();
        private readonly Dictionary<CommandId, Action> refusedActions = new Dictionary<CommandId, Action>();
        private CommandId lastRequestedId;
        private static readonly FieldInfo PhysicalRevisionField = typeof(CommitPhysicalObjectCommand).GetField(
            "<ExpectedPhysicalRevision>k__BackingField", BindingFlags.Instance | BindingFlags.NonPublic);
        private int depth;
        private bool replaying;
        // R2/R3 (doc 78): the host replays a joined computer's command and may run the game's own follow-ups to it.
        private int hostReplayDepth;
        private int followUpDepth;
        private PlayerId hostReplayPlayer;

        public ReplicatedTableAuthority(
            LocalTableAuthority inner,
            Func<MatchState> currentMatch,
            Action<CommandId> beginCommand,
            Action endCommand)
        {
            this.inner = inner ?? throw new ArgumentNullException(nameof(inner));
            this.currentMatch = currentMatch ?? throw new ArgumentNullException(nameof(currentMatch));
            this.beginCommand = beginCommand;
            this.endCommand = endCommand;
            inner.CommandAccepted += OnInnerAccepted; // first, before the views: see the class notes
        }

        public TableReplicationMode Mode { get; set; }

        /// <summary>Who plays on this computer (null: everyone, as offline).</summary>
        public Func<PlayerId, bool> IsLocalPlayer { get; set; }

        /// <summary>True while a command (made here or replayed) is running.</summary>
        public bool InsideCommand => depth > 0;

        /// <summary>True while a command from another computer is being replayed.</summary>
        public bool Replaying => replaying;

        /// <summary>
        /// R2/R3 (doc 78): true on the host while a joined computer's command is replayed with <see cref="ReplayAsHost"/>
        /// (follow-ups may be run for it with <see cref="RunFollowUps"/>).
        /// </summary>
        public bool InHostReplay => hostReplayDepth > 0;

        /// <summary>How often <see cref="ReplayAsHost"/> ran inside another command (diagnostics; expected 0).</summary>
        public int NestedHostReplays { get; private set; }

        /// <summary>Commands made here that the host has not sent back yet (client only).</summary>
        public int UnconfirmedCount => appliedHere.Count;

        /// <summary>
        /// VIEWFIX: true for a command this computer ran at once and the host has not sent back yet (client only).
        /// <see cref="Replay"/> of it changes nothing here (<see cref="ReplayOutcome.AlreadyApplied"/>).
        /// </summary>
        public bool RanHereUnconfirmed(CommandId id) => !id.IsEmpty && appliedHere.Contains(id);

        /// <summary>
        /// R4 (doc 78, "one writer for rules"): on a joined computer, which commands made here run at once on this table
        /// and are then sent (as every command was before): moving a piece. Every other command made here is not run:
        /// it is handed to <see cref="LocalCommandRequested"/> to be sent to the host as a request, and this table changes
        /// when the host's ordered copy of it comes back and is replayed like any other player's command. Null: every
        /// command runs here at once (offline, the host, the tests and the private session are unchanged).
        /// </summary>
        public Func<object, bool> PredictsLocally { get; set; }

        /// <summary>
        /// R4: true when the last <see cref="Submit{TCommand,TResult}"/> on this computer did not run the command but sent
        /// it to the host as a request. Its result is then the "not run" one (never a success): nothing was refused and
        /// nothing has happened yet; the table and the views follow when the host's copy arrives.
        /// </summary>
        public bool LastSubmitWasRequested { get; private set; }

        /// <summary>
        /// R4: how many requests this computer has made in all. A caller that reads it before a Submit and after it (and
        /// after anything else it submitted meanwhile) knows whether its command was sent as a request.
        /// </summary>
        public int RequestsMade { get; private set; }

        /// <summary>R4: requests made here that the host has not answered yet (a joined computer only).</summary>
        public int PendingRequestCount => requested.Count;

        /// <summary>R4: true while this request, made here, has no answer yet (no command back, no refusal, no whole table).</summary>
        public bool IsRequestPending(CommandId id) => requested.Contains(id);

        /// <summary>R4: how many requests were made inside a command of this computer's own (diagnostics; expected 0).</summary>
        public int NestedRequests { get; private set; }

        /// <summary>R4: true when the command last given to <see cref="Replay"/> was this computer's own request coming back.</summary>
        public bool LastReplayWasOwnRequest { get; private set; }

        /// <summary>R4: the id of the command last given to <see cref="Replay"/>.</summary>
        public CommandId LastReplayId { get; private set; }

        /// <summary>
        /// R4: while <see cref="LocalCommandAccepted"/> runs, true for the last command of the group being handed on (a
        /// command and what was made inside it). Only then is this table's revision the one every computer has after
        /// replaying the group in order, so only that message carries it for the exact check.
        /// </summary>
        public bool HandingOnLast { get; private set; }

        /// <summary>The last error from <see cref="LocalCommandAccepted"/> (it never leaves Submit); the reader clears it.</summary>
        public Exception LastSendFailure { get; set; }

        /// <summary>A command made on this computer was accepted here; online it is sent on from here.</summary>
        public event Action<object> LocalCommandAccepted;

        /// <summary>
        /// R4: a command made on this joined computer was not run here (<see cref="PredictsLocally"/>): it is sent to the
        /// host as a request from here.
        /// </summary>
        public event Action<object> LocalCommandRequested;

        public event Action<object> CommandAccepted
        {
            add => inner.CommandAccepted += value;
            remove => inner.CommandAccepted -= value;
        }

        public void Observe<TCommand, TResult>(Action<TCommand, TResult> listener) where TCommand : class
        {
            inner.Observe(listener);
        }

        public bool CanSubmit<TCommand>() where TCommand : class => inner.CanSubmit<TCommand>();

        /// <summary>
        /// PRIVACY-P6A (s150): set only on the host of a private development session (null everywhere else, so normal
        /// play and offline play are unchanged). It sees every command made on this computer first and may take it: the
        /// host's own card actions then go through the same private request pipeline as a guest's.
        /// </summary>
        public ITableCommandInterceptor Interceptor { get; set; }

        /// <summary>
        /// P8A (owner, 2026-11-13: "stop accepting gameplay inputs on a disconnected/stale table"): while this says so,
        /// nothing made on this computer changes the table (a joined computer whose connection is lost, or that is back
        /// in the room but has not yet received the host's table). Commands from the host (<see cref="Replay"/>) still
        /// run, and a whole table from the host still replaces this one. Null: never frozen.
        /// </summary>
        public Func<bool> Frozen { get; set; }

        /// <summary>
        /// Foundation stage (audit A2, owner "OK", 2026-11-13): the game's check of a command made on this computer at the
        /// top level (not one run inside another command, not a replay from another computer), before it runs. The host
        /// uses it so its own player's commands meet the same game checks as a joined computer's. False: not run.
        /// Null: no check.
        /// </summary>
        public Func<object, bool> LocalCheck { get; set; }

        /// <summary>How many commands made here the frozen table refused (diagnostics).</summary>
        public int RefusedWhileFrozen { get; private set; }

        public TResult Submit<TCommand, TResult>(TCommand command) where TCommand : class
        {
            LastSubmitWasRequested = false;
            if (!replaying && depth == 0 && Frozen != null && Frozen())
            {
                RefusedWhileFrozen++;
                return NotRun<TResult>(); // a stale table: nothing made here counts until the host's table is back
            }

            if (Interceptor != null && Interceptor.TrySubmit(command, out TResult taken)) return taken;
            if (Mode == TableReplicationMode.Offline) return inner.Submit<TCommand, TResult>(command);
            if (command == null) throw new ArgumentNullException(nameof(command));
            if (replaying) return NotRun<TResult>(); // the computer that made the change sends this one too
            CommandContext context = ContextOf(command);
            if (IsLocalPlayer != null && !context.RequestedByPlayerId.IsEmpty && !IsLocalPlayer(context.RequestedByPlayerId)
                // R2/R3: a follow-up the host makes to a joined computer's command, in that player's name.
                && !(followUpDepth > 0 && context.RequestedByPlayerId == hostReplayPlayer))
            {
                return NotRun<TResult>(); // another computer plays that seat
            }

            if (depth == 0 && LocalCheck != null && !LocalCheck(command)) return NotRun<TResult>(); // A2: the game refused it

            if (Mode == TableReplicationMode.Client && PredictsLocally != null && !context.Id.IsEmpty && !PredictsLocally(command))
            {
                // R4: a request. Nothing runs here; the host decides, and its ordered copy is replayed here like any
                // other player's command.
                requested.Add(context.Id);
                lastRequestedId = context.Id;
                RequestsMade++;
                if (depth == 0)
                {
                    HandingOnLast = true;
                    HandOn(command, true);
                }
                else
                {
                    // Made inside a command of this computer's own (a piece it moved): sent after that command, in order.
                    NestedRequests++;
                    outgoing.Add(command);
                    outgoingIsRequest.Add(true);
                }

                // False when the sender refused it at once (no shared table, no session, it could not be written):
                // nothing waits for the host then, and the caller goes on as after any command that was not run.
                LastSubmitWasRequested = requested.Contains(context.Id);
                return NotRun<TResult>();
            }

            slots.Add(outgoing.Count);
            outgoing.Add(null);
            outgoingIsRequest.Add(false);
            depth++;
            beginCommand?.Invoke(context.Id);
            try
            {
                return inner.Submit<TCommand, TResult>(command);
            }
            finally
            {
                endCommand?.Invoke();
                depth--;
                slots.RemoveAt(slots.Count - 1);
                if (depth == 0) Flush();
                LastSubmitWasRequested = false; // this command ran here, whatever was asked for inside it
            }
        }

        /// <summary>
        /// R4: what to do here if the host refuses the request this computer made last (see
        /// <see cref="LastSubmitWasRequested"/>, <see cref="RequestsMade"/>) and that is still unanswered: a gesture that left a piece where the player dropped it puts it back.
        /// It runs at most once, from <see cref="TakeRefusal"/>; an accepted request and a whole table forget it.
        /// </summary>
        public void WhenLastRequestRefused(Action putBack)
        {
            if (putBack == null || lastRequestedId.IsEmpty || !requested.Contains(lastRequestedId)) return;
            refusedActions[lastRequestedId] = putBack;
        }

        /// <summary>
        /// R4: the host answered that it did not run this command. A request made here stops waiting (and its
        /// <see cref="WhenLastRequestRefused"/> action runs); a command this computer ran at once stops counting as
        /// unconfirmed. Returns 1 for a request of ours, 2 for a command run here at once, 0 for one not known here.
        /// </summary>
        public int TakeRefusal(CommandId id)
        {
            if (id.IsEmpty) return 0;
            if (requested.Remove(id))
            {
                if (refusedActions.TryGetValue(id, out Action putBack))
                {
                    refusedActions.Remove(id);
                    putBack();
                }

                return 1;
            }

            return appliedHere.Remove(id) ? 2 : 0;
        }

        /// <summary>
        /// Runs a command that came from another computer. The caller asks for the whole table again when a command
        /// accepted elsewhere is rejected here (the tables went apart).
        /// </summary>
        public ReplayOutcome Replay(object command)
        {
            if (command == null) throw new ArgumentNullException(nameof(command));
            CommandContext context = ContextOf(command);
            LastReplayWasOwnRequest = false;
            LastReplayId = context.Id;
            if (!context.Id.IsEmpty && appliedHere.Remove(context.Id)) return ReplayOutcome.AlreadyApplied;
            if (!context.Id.IsEmpty && requested.Remove(context.Id))
            {
                // R4: this computer's own request, as the host ran it: replayed like any other player's command.
                LastReplayWasOwnRequest = true;
                refusedActions.Remove(context.Id);
            }

            MatchState match = currentMatch();
            if (match == null || (!context.MatchId.IsEmpty && context.MatchId != match.Id)) return ReplayOutcome.OtherTable;
            if (!inner.HasHandlerFor(command.GetType())) return ReplayOutcome.Unknown;
            Restamp(command, context, match);
            bool wasReplaying = replaying;
            replaying = true;
            depth++;
            beginCommand?.Invoke(context.Id);
            try
            {
                bool accepted = inner.SubmitObject(command);
                LastReplayRefusal = accepted ? string.Empty : DescribeRefusal(inner.LastRefusal); // PHY-5
                return accepted ? ReplayOutcome.Accepted : ReplayOutcome.Rejected;
            }
            finally
            {
                endCommand?.Invoke();
                depth--;
                replaying = wasReplaying;
            }
        }

        /// <summary>
        /// R2/R3 (doc 78, "rule chains on the host"): the host's replay of a joined computer's command. It is checked and
        /// run exactly as <see cref="Replay"/> runs it, but the command and every follow-up the game makes to it inside
        /// <see cref="RunFollowUps"/> are collected in the order they began and handed to
        /// <see cref="LocalCommandAccepted"/> when it ends, so the host sends the command and what follows from it to
        /// everyone, once, in one order (the caller does not send the command on by hand). Anything submitted outside
        /// <see cref="RunFollowUps"/> while it runs is still not run, as in any replay. Host only; elsewhere it is
        /// <see cref="Replay"/>.
        /// </summary>
        public ReplayOutcome ReplayAsHost(object command)
        {
            if (Mode != TableReplicationMode.Host) return Replay(command);
            if (replaying || depth > 0)
            {
                // Inside another command or replay (not expected: the host replays a joined computer's command from its
                // message loop). Nothing can be collected here, so the command is replayed plainly and, when accepted,
                // still handed on at once: the caller sends nothing by hand, and an accepted command is never left unsent.
                ReplayOutcome nested = Replay(command);
                if (nested == ReplayOutcome.Accepted)
                {
                    NestedHostReplays++;
                    try
                    {
                        HandingOnLast = false; // inside another command: this table's revision is not this command's
                        LocalCommandAccepted?.Invoke(command);
                    }
                    catch (Exception exception)
                    {
                        LastSendFailure = exception;
                    }
                }

                return nested;
            }

            if (command == null) throw new ArgumentNullException(nameof(command));
            CommandContext context = ContextOf(command);
            MatchState match = currentMatch();
            if (match == null || (!context.MatchId.IsEmpty && context.MatchId != match.Id)) return ReplayOutcome.OtherTable;
            if (!inner.HasHandlerFor(command.GetType())) return ReplayOutcome.Unknown;
            Restamp(command, context, match);
            replaying = true;
            hostReplayDepth++;
            hostReplayPlayer = context.RequestedByPlayerId;
            slots.Add(outgoing.Count);
            outgoing.Add(null);
            outgoingIsRequest.Add(false);
            depth++;
            beginCommand?.Invoke(context.Id);
            try
            {
                bool accepted = inner.SubmitObject(command);
                LastReplayRefusal = accepted ? string.Empty : DescribeRefusal(inner.LastRefusal); // PHY-5
                return accepted ? ReplayOutcome.Accepted : ReplayOutcome.Rejected;
            }
            finally
            {
                endCommand?.Invoke();
                depth--;
                slots.RemoveAt(slots.Count - 1);
                hostReplayDepth--;
                hostReplayPlayer = PlayerId.Empty;
                replaying = false;
                if (depth == 0) Flush();
            }
        }

        /// <summary>
        /// R2/R3 (doc 78): runs the game's reaction to the command the host is replaying (<see cref="InHostReplay"/>).
        /// Commands it submits are made here, by the host: they run (also in the name of the player whose command is
        /// being replayed), are not "replaying" for the game and the views, and are sent on after that command. Outside
        /// a host replay the reaction simply runs.
        /// </summary>
        public void RunFollowUps(Action reaction)
        {
            if (reaction == null) throw new ArgumentNullException(nameof(reaction));
            if (hostReplayDepth == 0)
            {
                reaction();
                return;
            }

            bool wasReplaying = replaying;
            replaying = false;
            followUpDepth++;
            try
            {
                reaction();
            }
            finally
            {
                followUpDepth--;
                replaying = wasReplaying;
            }
        }

        /// <summary>
        /// P8A STAGE-A PHY-5: why the last replayed command was not accepted here: the handler's own result (a status or
        /// an error code), or a short note when no handler ran it. Never card contents.
        /// </summary>
        public string LastReplayRefusal { get; private set; } = string.Empty;

        /// <summary>A short, safe description of a refused command's result (its status or error fields).</summary>
        public static string DescribeRefusal(object result)
        {
            if (result == null) return "no result";
            Type type = result.GetType();
            if (type.IsEnum || type.IsPrimitive) return result.ToString();
            string text = string.Empty;
            foreach (string name in new[] { "Status", "Error", "Failure", "Reason" })
            {
                PropertyInfo property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public);
                if (property == null || property.GetIndexParameters().Length != 0) continue;
                object value = property.GetValue(result);
                if (value == null) continue;
                Type valueType = value.GetType();
                if (!(valueType.IsEnum || valueType.IsPrimitive)) continue; // codes only: no strings, no nested data
                text += (text.Length > 0 ? ", " : string.Empty) + name + " " + value;
            }

            return text.Length > 0 ? type.Name + ": " + text : type.Name;
        }

        /// <summary>A whole table arrived: commands made here before it are no longer waiting to come back.</summary>
        public void ForgetAppliedCommands()
        {
            appliedHere.Clear();
            requested.Clear(); // R4: the whole table is the answer to everything asked before it
            refusedActions.Clear();
        }

        /// <summary>A command made here that will not come back from the host (it was sent as the whole table).</summary>
        public void ForgetCommand(object command)
        {
            if (command == null) return;
            CommandId id = ContextOf(command).Id;
            if (!id.IsEmpty) appliedHere.Remove(id);
        }

        /// <summary>The command's who / ID / revision part (every table command has one).</summary>
        public CommandContext ContextOf(object command)
        {
            if (command is ITabletopCommand tabletop) return tabletop.Context;
            FieldInfo field = ContextField(command.GetType());
            return field != null ? (CommandContext)field.GetValue(command) : default; // none: run here as it is
        }

        private void OnInnerAccepted(object command)
        {
            // R2/R3: the command the host is replaying (ReplayAsHost) is collected too; its follow-ups are not "replaying".
            if (Mode == TableReplicationMode.Offline || (replaying && hostReplayDepth == 0) || slots.Count == 0) return;
            CommandId id = ContextOf(command).Id;
            if (Mode == TableReplicationMode.Client && !id.IsEmpty) appliedHere.Add(id);
            outgoing[slots[slots.Count - 1]] = command;
        }

        private void Flush()
        {
            if (outgoing.Count == 0) return;
            int last = -1;
            for (int i = outgoing.Count - 1; i >= 0 && last < 0; i--)
            {
                if (outgoing[i] != null) last = i;
            }

            for (int i = 0; i < outgoing.Count; i++)
            {
                object command = outgoing[i];
                if (command == null) continue;
                HandingOnLast = i == last;
                HandOn(command, outgoingIsRequest[i]);
            }

            outgoing.Clear();
            outgoingIsRequest.Clear();
        }

        private void HandOn(object command, bool request)
        {
            try
            {
                if (request) LocalCommandRequested?.Invoke(command);
                else LocalCommandAccepted?.Invoke(command);
            }
            catch (Exception exception)
            {
                // Never out of Submit (the move itself was made); the sender reads it and asks for the table again.
                LastSendFailure = exception;
            }
        }

        // The command is checked against this table: its expected revision becomes this table's (the other computer
        // made it against its own copy, one or more changes behind or ahead), and a physics commit's expected
        // physical revision becomes the piece's here. Everything else is checked as usual.
        private void Restamp(object command, CommandContext context, MatchState match)
        {
            FieldInfo field = ContextField(command.GetType());
            if (field != null && !context.Id.IsEmpty && !context.RequestedByPlayerId.IsEmpty)
            {
                CommandContext here = new CommandContext(
                    context.Id,
                    match.Id,
                    context.RequestedByPlayerId,
                    context.ExpectedRevision.HasValue ? match.Revision : (long?)null);
                field.SetValue(command, here);
            }

            if (command is CommitPhysicalObjectCommand commit && PhysicalRevisionField != null && match.ContainsObject(commit.ObjectId))
            {
                TabletopObjectState state = match.GetObject(commit.ObjectId);
                PhysicalRevisionField.SetValue(command, state.PhysicalRevision);
            }
        }

        private FieldInfo ContextField(Type type)
        {
            if (contextFields.TryGetValue(type, out FieldInfo cached)) return cached;
            FieldInfo found = null;
            for (Type at = type; at != null && found == null; at = at.BaseType)
            {
                foreach (FieldInfo field in at.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (field.FieldType == typeof(CommandContext))
                    {
                        found = field;
                        break;
                    }
                }
            }

            contextFields[type] = found;
            return found;
        }

        // The result of a command that is not run here: every field at its default, so "Succeeded" is false. One per
        // result type, made once (a game asking every frame for a seat played elsewhere allocates nothing).
        private readonly Dictionary<Type, object> notRun = new Dictionary<Type, object>();

        private TResult NotRun<TResult>()
        {
            if (typeof(TResult).IsValueType) return default;
            if (!notRun.TryGetValue(typeof(TResult), out object result))
            {
                result = FormatterServices.GetUninitializedObject(typeof(TResult));
                notRun.Add(typeof(TResult), result);
            }

            return (TResult)result;
        }
    }

    /// <summary>
    /// MP-2: new piece and pile IDs. Inside a command they are made from the command's ID and a counter, so every
    /// computer that runs the command makes the same IDs; outside one (setting up a table) they are new GUIDs, as before.
    /// </summary>
    public sealed class CommandScopedIdentitySource : ITabletopComponentIdentitySource
    {
        private readonly List<Guid> scopes = new List<Guid>(4);
        private readonly List<int> counters = new List<int>(4);
        private readonly byte[] bytes = new byte[16];

        public void Begin(Guid commandId)
        {
            scopes.Add(commandId);
            counters.Add(0);
        }

        public void End()
        {
            if (scopes.Count == 0) return;
            scopes.RemoveAt(scopes.Count - 1);
            counters.RemoveAt(counters.Count - 1);
        }

        /// <summary>True while that command (or one inside it) is running.</summary>
        public bool IsRunning(Guid commandId)
        {
            for (int i = 0; i < scopes.Count; i++)
            {
                if (scopes[i] == commandId) return true;
            }

            return false;
        }

        public TabletopObjectId NextObjectId() => new TabletopObjectId(Next());

        public ContainerId NextContainerId() => new ContainerId(Next());

        private Guid Next()
        {
            int top = scopes.Count - 1;
            if (top < 0 || scopes[top] == Guid.Empty) return Guid.NewGuid();
            int counter = ++counters[top];
            byte[] source = scopes[top].ToByteArray();
            ulong first = Mix(source, counter, 0x9E3779B97F4A7C15UL);
            ulong second = Mix(source, counter, 0xC2B2AE3D27D4EB4FUL);
            for (int i = 0; i < 8; i++)
            {
                bytes[i] = (byte)(first >> (i * 8));
                bytes[i + 8] = (byte)(second >> (i * 8));
            }

            return new Guid(bytes);
        }

        /// <summary>A seed for the command's random numbers (the same on every computer).</summary>
        public static int SeedOf(Guid commandId)
        {
            ulong mixed = Mix(commandId.ToByteArray(), 0, 0x94D049BB133111EBUL);
            return (int)(mixed ^ (mixed >> 32));
        }

        private static ulong Mix(byte[] source, int counter, ulong salt)
        {
            ulong hash = 14695981039346656037UL ^ salt;
            for (int i = 0; i < source.Length; i++)
            {
                hash ^= source[i];
                hash *= 1099511628211UL;
            }

            hash ^= (ulong)(uint)counter;
            hash *= 1099511628211UL;
            hash ^= hash >> 31;
            hash *= 0xBF58476D1CE4E5B9UL;
            hash ^= hash >> 29;
            return hash;
        }
    }
}
