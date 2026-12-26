using System;
using System.Collections.Generic;
using System.Globalization;
using ConsoleCards.Application.Random;
using ConsoleCards.Core.Coordinates;
using ConsoleCards.Core.Domain;
using ConsoleCards.Core.Domain.Containers;
using ConsoleCards.Core.Domain.PlayerLayouts;
using ConsoleCards.Core.Identifiers;
using ConsoleCards.Core.Randomness;
using ConsoleCards.GameTemplates;
using ConsoleCards.GameTemplates.Definitions;

namespace ConsoleCards.Games.TrapFloor
{
    /// <summary>
    /// Builds the authored Trap Floor starting setup for 2, 3 or 4 Players (PLACE-1, owner 2026-10-21): the seats
    /// used are picked from the standard four-seat layout by the platform rule (<see cref="PlayerLayoutSeatRules"/>),
    /// facing the board and spread out round the table.
    /// </summary>
    public static class TrapFloorTemplateFactory
    {
        public const int StandardPlayerCount = 4;
        /// <summary>
        /// Content sets with this role are the floor groups (doc 18 §15.6). Each draws its count at random, and
        /// together they must fill the Grid.
        /// </summary>
        public const string FloorContentRole = "floor";
        public const string ControllerInputContentSetId = "trap-floor-controller-inputs";

        /// <summary>FLOORS-1 (owner, 2026-10-21): the smallest floor; each floor is one row and one column smaller.</summary>
        public const int MinimumFloorSize = 4; // owner, 2026-11-04: the last floor is 4x4 (6x6, 5x5, 4x4)

        private const double PlayerConsoleRadius = 6.1d;

        /// <summary>
        /// T-1 (owner, 2026-10-23): the floor lies on a 35 x 24" playmat. One table unit is 2.5", a card's width, so a
        /// 2.5 x 3.5" card is 1 x 1.4.
        /// </summary>
        public const double PlayMatWidth = 14d;
        public const double PlayMatDepth = 9.6d;

        // Each Console stands this far out from the playmat's edge (to its middle: half a Console's depth with its
        // card slots, 2.48, plus a gap).
        private const double ConsoleOutsidePlayMat = 2.7d;

        // T-2: how far a seat reaches from its Console's middle: across (the Console with its piles, hand and starting
        // Abilities beside it) and deep (the Console with its card slots); and the table's margin past the pieces.
        private const double SeatReachAcross = 7.5d;
        private const double SeatReachDeep = 2.6d;
        private const double TableEdgeMargin = 0.5d;
        // Trap Floor's placement choices beside each Console (console-local along-z). Positions come from
        // ConsoleAdjacentPlacement with its Standard settings (gap, pile size, clearance and margin rules).
        // Right side: Controller Deck, then the Hand zone; left side: Action stack, then the staging row (the Avatar's starting Abilities).
        private const double ControllerDeckAlongZ = 0d;
        // Each seat's Controller Deck rests in a bay marked Draw (default maximum pile height).
        private static readonly GameTemplatePileStyle ControllerDeckPileStyle =
            new GameTemplatePileStyle(GameTemplateBayMark.Draw);
        // T-1: on the playmat, left of the 6x6 floor (full-size tiles) below the Ability piles, clear of the Consoles
        // (collapsed tiles are set aside on the right).
        private const double FloorfallDiceX = -10.35d; // BOARD-2: off the playmat, the bottom-left corner
        private const double FloorfallDiceY = -9d;
        private const double FloorfallDiceSpacing = 0.9d;
        private const double DirectionDieGap = 1.2d;
        // The Blind trap's direction die (doc 18; TrapFloorAbilityResolution requires a d4).
        private const int BlindDieSideCount = 4;
        private const float DefaultCameraOrthographicSize = 7.35f;
        private const string MainConsoleSlotKey = "Main";

        public static TrapFloorTemplateDefinition CreateStandardFourPlayer()
        {
            throw MissingAuthoredDefinition();
        }

        public static TrapFloorTemplateDefinition CreateStandardFourPlayer(IRandomValueSource randomValueSource)
        {
            throw MissingAuthoredDefinition();
        }

        public static TrapFloorTemplateDefinition CreateStandardFourPlayer(
            IRandomValueSource randomValueSource,
            TrapFloorStage03Configuration stage03Configuration)
        {
            throw MissingAuthoredDefinition();
        }

        public static TrapFloorTemplateDefinition CreateStandardFourPlayer(
            IRandomValueSource randomValueSource,
            GameDefinitionData gameDefinition)
        {
            return CreateStandardFourPlayer(randomValueSource, gameDefinition, null);
        }

        public static TrapFloorTemplateDefinition CreateStandardFourPlayer(
            IRandomValueSource randomValueSource,
            GameDefinitionData gameDefinition,
            string selectedModeStableId)
        {
            return CreateStandardFourPlayer(randomValueSource, gameDefinition, selectedModeStableId, null);
        }

        /// <summary>
        /// As above, with the Console layout: each avatar enters the Main slot in Main's layout default
        /// orientation relative to its Console. Without a layout the avatar keeps yaw 0 (previous behaviour).
        /// </summary>
        public static TrapFloorTemplateDefinition CreateStandardFourPlayer(
            IRandomValueSource randomValueSource,
            GameDefinitionData gameDefinition,
            string selectedModeStableId,
            ConsoleLayoutData consoleLayout)
        {
            return CreateStandardFourPlayer(randomValueSource, gameDefinition, selectedModeStableId, consoleLayout, 0);
        }

        /// <summary>How many floors a game has: its authored grid down to <see cref="MinimumFloorSize"/>.</summary>
        public static int FloorCountFor(GridDefinitionData grid)
        {
            if (grid == null) throw new ArgumentNullException(nameof(grid));
            return Math.Max(1, Math.Min(grid.Rows, grid.Columns) - MinimumFloorSize + 1);
        }

        /// <summary>
        /// FLOORS-1 (owner, 2026-10-21): one floor of the game. Floor 0 is the authored grid; each later floor is
        /// one row and one column smaller and is dealt fresh, with the same tile mix scaled down (both Exits and
        /// at least the mode's Key count always stay).
        /// </summary>
        public static TrapFloorTemplateDefinition CreateStandardFourPlayer(
            IRandomValueSource randomValueSource,
            GameDefinitionData gameDefinition,
            string selectedModeStableId,
            ConsoleLayoutData consoleLayout,
            int floorIndex)
        {
            return CreateStandardFourPlayer(randomValueSource, gameDefinition, selectedModeStableId, consoleLayout, floorIndex, null);
        }

        /// <summary>
        /// LAYOUT-1 (owner, 2026-10-21): as above, dealt with the players' saved table layout (null: the default
        /// places). The layout places each seat's Console (its hand zone and staging row follow it), the shared piles,
        /// the floor dice and the board's centre; a smaller floor shrinks around that centre.
        /// </summary>
        public static TrapFloorTemplateDefinition CreateStandardFourPlayer(
            IRandomValueSource randomValueSource,
            GameDefinitionData gameDefinition,
            string selectedModeStableId,
            ConsoleLayoutData consoleLayout,
            int floorIndex,
            TrapFloorTableLayout tableLayout)
        {
            return CreateStandardFourPlayer(
                randomValueSource, gameDefinition, selectedModeStableId, consoleLayout, floorIndex, tableLayout, StandardPlayerCount);
        }

        /// <summary>
        /// PLACE-1 (owner, 2026-10-21): as above, for <paramref name="playerCount"/> players (2, 3 or 4 within the
        /// game's authored range). Only those seats are dealt; the shared Controller deck holds 56 cards (7 of each
        /// input) and the Ability deck 6 copies of each Ability the mode uses. SETUP-1: <paramref name="tableSetup"/> is the game's default table setup (the board,
        /// the Consoles, the shared piles, the dice and the pieces beside every Console); the saved table layout still
        /// wins over it. Null: the built-in places.
        /// </summary>
        public static TrapFloorTemplateDefinition CreateStandardFourPlayer(
            IRandomValueSource randomValueSource,
            GameDefinitionData gameDefinition,
            string selectedModeStableId,
            ConsoleLayoutData consoleLayout,
            int floorIndex,
            TrapFloorTableLayout tableLayout,
            int playerCount,
            TrapFloorTableSetup tableSetup = null,
            IReadOnlyList<ObjectDefinitionId> seatAvatars = null,
            TrapFloorFloorRecipe recipe = null)
        {
            if (randomValueSource == null) throw new ArgumentNullException(nameof(randomValueSource));
            if (gameDefinition == null) throw new ArgumentNullException(nameof(gameDefinition));
            int floorCount = FloorCountFor(gameDefinition.Grid);
            if (recipe != null) floorCount = Math.Max(1, Math.Min(floorCount, recipe.FloorCount));
            if (floorIndex < 0 || floorIndex >= floorCount) throw new ArgumentOutOfRangeException(nameof(floorIndex));
            TableCoordinate? boardCenter = tableLayout?.BoardCenter
                ?? (tableSetup != null ? tableSetup.BoardCenter : (TableCoordinate?)null);
            if (floorIndex > 0 || boardCenter.HasValue)
            {
                gameDefinition = WithFloorGrid(gameDefinition, floorIndex, boardCenter);
            }

            ModeDefinitionData activeMode = ValidateAndResolveMode(gameDefinition, selectedModeStableId, playerCount);
            Guid gameDefinitionId = ParseStableGuid(gameDefinition.StableId, "Game");
            GridDefinitionData grid = gameDefinition.Grid;
            IReadOnlyList<TrapFloorFloorContentDefinition> floorContent =
                ResolveFloorContent(gameDefinition, activeMode, grid, randomValueSource, floorIndex > 0, recipe);
            IReadOnlyList<TrapFloorAvatarSetup> avatars = ResolveAvatars(gameDefinition, activeMode);
            IReadOnlyList<CardDefinitionData> controllerInputCards = ResolveControllerInputCards(gameDefinition);
            ConsoleSlotDefinitionData mainSlot = ResolveConsoleSlot(gameDefinition.Console, "Main", 1);
            ConsoleSlotDefinitionData sideSlots = ResolveConsoleSlot(gameDefinition.Console, "Side", 1);
            if (mainSlot.PhysicalSlotCount != 1)
                throw new ArgumentException("Trap Floor Console requires exactly one authored Main Slot.", nameof(gameDefinition));
            PlayerLayoutDefinition playerLayout =
                PlayerLayoutSeatRules.ForPlayerCount(PlayerLayoutPresets.StandardFourPlayer, playerCount);
            float? mainSlotYawOffset = ResolveMainSlotYawOffset(consoleLayout);
            IReadOnlyList<int> extraConsoleSlotCapacities =
                ResolveExtraConsoleSlotCapacities(consoleLayout, sideSlots.PhysicalSlotCount);
            ConsoleAdjacentPlacement adjacentPlacement = new ConsoleAdjacentPlacement(
                consoleLayout,
                ConsoleAdjacentPlacementSettings.Standard);
            TrapFloorSeatPieces seatPieces = CreateSeatPieces(
                adjacentPlacement,
                MaximumStartingAbilityCount(avatars, playerCount),
                tableSetup != null ? tableSetup.SeatPieces : TrapFloorSeatPiecesLayout.Default);
            GameTemplateId templateId = new GameTemplateId(
                string.Equals(activeMode.StableId, gameDefinition.DefaultModeStableId, StringComparison.OrdinalIgnoreCase)
                    ? gameDefinitionId
                    : CreateGuid(1, StableStringHash(activeMode.StableId)));
            PlayAreaId boardPlayAreaId = new PlayAreaId(CreateGuid(2, 1));
            ObjectDefinitionId pawnDefinitionId = new ObjectDefinitionId(CreateGuid(20, 8));
            ObjectDefinitionId dieDefinitionId = new ObjectDefinitionId(CreateGuid(20, 10));
            ObjectDefinitionId blindDieDefinitionId = new ObjectDefinitionId(CreateGuid(20, 11));

            List<GameTemplateObjectDefinition> objectDefinitions = BuildObjectDefinitions(
                gameDefinition,
                avatars,
                pawnDefinitionId,
                dieDefinitionId,
                blindDieDefinitionId);
            List<GameTemplateSeatDefinition> seats = new List<GameTemplateSeatDefinition>(playerCount);
            List<GameTemplateContainerDefinition> containers = new List<GameTemplateContainerDefinition>();
            List<GameTemplateObjectInstanceDefinition> objects = new List<GameTemplateObjectInstanceDefinition>();
            List<GameTemplateContainerMembership> memberships = new List<GameTemplateContainerMembership>();
            List<TrapFloorPlayerSetupDefinition> players = new List<TrapFloorPlayerSetupDefinition>(playerCount);
            Dictionary<TabletopObjectId, string> labels = new Dictionary<TabletopObjectId, string>();
            Dictionary<TrapFloorCoordinate, TabletopObjectId> floorCardIds =
                new Dictionary<TrapFloorCoordinate, TabletopObjectId>();

            CreateFloorBoard(floorContent, grid, randomValueSource, floorCardIds, labels, objects);

            TrapFloorCoordinate[] startingCorners = AssignStartingCorners(playerLayout, grid, playerCount);
            // D3 (owner, 2026-11-02: "by default don't add any avatar to any player's Console; the players choose"):
            // a seat starts with an Avatar only when it already chose one (a later floor or stage of the same game).
            TrapFloorAvatarSetup[] seatAvatar = ChooseSeatAvatars(avatars, seatAvatars, playerCount);

            // TABLE-1 (owner, 2026-10-21, as in the playtest): one Controller deck for everyone beside the board.
            // Owner, 2026-11-03: the CONSOLE CARDS deck lies with ABILITIES, ABILITY DISCARD, AVATARS and STARTING
            // ABILITIES: under ABILITIES, on the board's side of that row, unless the players saved a layout of their own
            // (the game's set-up place for it, by the far corner, is no longer used).
            // Owner, 2026-12-26 ("we can't have a combined console deck… 56 cards in each deck and 7 of each type"): every
            // seat has its own Console deck, owned by that seat, in the bay beside its Console (right of the Console,
            // before the hand zone). Its cards go back into it at every Buy Phase.
            // The decks themselves are laid after the game's shared piles (below), clear of them.
            TabletopPose[] seatConsoles = new TabletopPose[playerCount];
            for (int seatIndex = 0; seatIndex < playerCount; seatIndex++)
            {
                playerLayout.TryGetSeat(seatIndex, out PlayerSeatLayoutEntry layoutSeat);
                TabletopPose seatConsole = tableLayout?.SeatConsole(seatIndex) ?? ConsolePoseFor(layoutSeat, tableSetup);
                seatConsoles[seatIndex] = seatConsole;
                ContainerId controllerDeckId = ConsoleDeckIdFor(seatIndex);
                CreatePlayerSetup(
                    seatIndex,
                    layoutSeat,
                    startingCorners[seatIndex],
                    seatAvatar[seatIndex],
                    pawnDefinitionId,
                    grid,
                    mainSlot,
                    sideSlots,
                    controllerDeckId,
                    seatConsole,
                    seats,
                    containers,
                    memberships,
                    objects,
                    labels,
                    players,
                    mainSlotYawOffset,
                    seatPieces,
                    extraConsoleSlotCapacities);
            }

            TabletopObjectId floorfallXAxisDieId = new TabletopObjectId(CreateGuid(60, 1));
            TabletopObjectId floorfallYAxisDieId = new TabletopObjectId(CreateGuid(60, 2));
            TableCoordinate xAxisDie = tableLayout?.DieX?.Position
                ?? tableSetup?.XAxisDie
                ?? new TableCoordinate(FloorfallDiceX - (FloorfallDiceSpacing * 0.5d), FloorfallDiceY);
            TableCoordinate yAxisDie = tableLayout?.DieY?.Position
                ?? tableSetup?.YAxisDie
                ?? new TableCoordinate(FloorfallDiceX + (FloorfallDiceSpacing * 0.5d), FloorfallDiceY);
            // SETUP-1: the d4 follows a saved Y die; otherwise it has its own place in the table setup.
            TableCoordinate directionDie = tableLayout?.DieY == null && tableSetup != null
                ? tableSetup.DirectionDie
                : new TableCoordinate(yAxisDie.X + DirectionDieGap, yAxisDie.Y); // SETUP-2: room so the d4 never touches the d6
            objects.Add(CreateFloorfallDie(floorfallXAxisDieId, dieDefinitionId, xAxisDie.X, xAxisDie.Y));
            objects.Add(CreateFloorfallDie(floorfallYAxisDieId, dieDefinitionId, yAxisDie.X, yAxisDie.Y));
            // D4-1 (owner, 2026-10-21): the d4 the Blind trap rolls for its direction lies beside the floor dice
            // (next to the Y die, so it follows a saved table layout too).
            objects.Add(CreateFloorfallDie(
                new TabletopObjectId(CreateGuid(60, 3)),
                blindDieDefinitionId,
                directionDie.X,
                directionDie.Y,
                BlindDieSideCount));

            ContainerId abilityDeckId = CreateAbilityDeck(
                gameDefinition, playerCount, grid, randomValueSource, containers, memberships, objects, labels,
                tableLayout?.AbilityDeck ?? SetupPlace(tableSetup, setup => setup.AbilityDeck),
                recipe,
                floorContent);
            ContainerId abilityDiscardId = CreateAbilityDiscard(
                grid,
                containers,
                memberships,
                tableLayout?.AbilityDiscard ?? SetupPlace(tableSetup, setup => setup.AbilityDiscard));
            CreateAvatarPiles(
                avatars,
                seatAvatar,
                tableLayout?.AbilityDeck ?? SetupPlace(tableSetup, setup => setup.AbilityDeck) ?? AbilityDeckPose(grid),
                tableLayout?.AbilityDiscard ?? SetupPlace(tableSetup, setup => setup.AbilityDiscard),
                containers,
                memberships,
                objects,
                labels);

            List<TableCoordinate> sharedPiles = PlacedSharedPiles(containers);
            for (int seatIndex = 0; seatIndex < playerCount; seatIndex++)
            {
                CreateSharedControllerDeck(
                    controllerInputCards, playerCount, grid, randomValueSource, containers, memberships, objects, labels,
                    SeatConsoleDeckPose(seatConsoles[seatIndex], seatPieces.ControllerDeck, sharedPiles, CreateBoardBounds(grid)),
                    seatIndex);
            }

            TabletopBounds boardBounds = CreateBoardBounds(grid);
            // A saved layout is the players' own choice of places: the default seat check does not apply to it.
            if (!adjacentPlacement.UsesFallbackShape && (tableLayout == null || !tableLayout.HasSeatPlaces))
            {
                CheckSeatPlacement(adjacentPlacement, seatPieces, playerLayout, boardBounds, tableSetup);
            }
            GameTemplate template = new GameTemplate(
                templateId,
                GameTemplate.CurrentSchemaVersion,
                floorIndex == 0
                    ? $"{gameDefinition.DisplayName} — {activeMode.DisplayName}"
                    : $"{gameDefinition.DisplayName} — {activeMode.DisplayName} — Floor {floorIndex + 1}",
                gameDefinition.ManualRules,
                playerLayout.Id,
                playerCount,
                seats,
                containers,
                objects,
                memberships,
                new[] { new GameTemplatePlayAreaDefinition(boardPlayAreaId, boardBounds, boardBounds) },
                new[]
                {
                    new GameTemplateCameraBookmarkDefinition(
                        "Trap Floor Tabletop",
                        boardBounds.Center,
                        ScaleCameraSize(grid)),
                });
            GameTemplateContentCatalog catalog = new GameTemplateContentCatalog(
                objectDefinitions,
                CatalogLayouts(playerLayout));

            return new TrapFloorTemplateDefinition(
                gameDefinition,
                activeMode,
                template,
                catalog,
                playerLayout,
                boardPlayAreaId,
                floorCardIds,
                floorContent,
                labels,
                players,
                floorfallXAxisDieId,
                floorfallYAxisDieId,
                floorIndex,
                floorCount,
                abilityDeckId,
                abilityDiscardId,
                tableLayout != null,
                recipe != null ? recipe.RequiredKeys : -1); // NEXTFLOOR-1: the floor's own Key requirement
        }

        // TABLE-1 (owner, 2026-10-21): the Ability discard pile, just above the Ability deck. Used Abilities go there;
        // when the Ability deck runs out, the discard is shuffled into it.
        private static ContainerId CreateAbilityDiscard(
            GridDefinitionData grid,
            List<GameTemplateContainerDefinition> containers,
            List<GameTemplateContainerMembership> memberships,
            TabletopPose? placed = null)
        {
            ContainerId discardId = new ContainerId(CreateGuid(71, 3));
            TabletopPose deckPose = AbilityDeckPose(grid);
            containers.Add(new GameTemplateContainerDefinition(
                discardId,
                ContainerKind.DiscardPile,
                SeatId.Empty,
                ObjectVisibility.Public,
                0,
                true,
                placed ?? new TabletopPose(
                    new TableCoordinate(deckPose.Position.X, deckPose.Position.Y + AbilityDiscardAboveDeck),
                    0f,
                    0,
                    0),
                displayName: AbilityDiscardName));
            memberships.Add(new GameTemplateContainerMembership(discardId, Array.Empty<TabletopObjectId>()));
            return discardId;
        }

        // TABLE-1 (owner, 2026-10-21): every player's set of Controller Cards in one shuffled, face-down deck off the
        // board's bottom-right corner (the Ability piles are beside its left side). Paid cards go straight back into it.
        // Owner, 2026-10-21 (layout shown in a screenshot): the Ability deck beside the board's left side, level with
        // its middle, with the discard pile above it.
        private const double AbilityDiscardAboveDeck = 2.0d;
        private const double AbilityPilesClearanceX = 1.4d;

        private static ContainerId CreateSharedControllerDeck(
            IReadOnlyList<CardDefinitionData> controllerInputCards,
            int playerCount,
            GridDefinitionData grid,
            IRandomValueSource randomValueSource,
            List<GameTemplateContainerDefinition> containers,
            List<GameTemplateContainerMembership> memberships,
            List<GameTemplateObjectInstanceDefinition> objects,
            Dictionary<TabletopObjectId, string> labels,
            TabletopPose? placed = null,
            int seatIndex = 0)
        {
            // Seat 1 keeps the shared deck's id; the other seats' decks are their own containers.
            ContainerId deckId = ConsoleDeckIdFor(seatIndex);
            TabletopBounds board = CreateBoardBounds(grid);
            containers.Add(new GameTemplateContainerDefinition(
                deckId,
                ContainerKind.Deck,
                new SeatId(CreateGuid(40, seatIndex + 1)), // the seat whose deck it is (its draws fill that seat's hand)
                ObjectVisibility.Public,
                0,
                true,
                placed ?? new TabletopPose(
                    new TableCoordinate(board.Maximum.X + AbilityDeckClearanceX, board.Minimum.Y - AbilityDeckClearanceY),
                    0f,
                    0,
                    0),
                pileStyle: ControllerDeckPileStyle,
                displayName: ConsoleCardDeckName));

            // Rules v1.151126 (owner, 2026-11-15): 56 cards, 7 of each input, whatever the player count; since 2026-12-26
            // one such deck per seat. The card IDs keep their old pattern (copy × 10000 + input), plus seat × 100000, so
            // seat 1's cards keep the ids the shared deck had and every card tells whose deck it belongs to.
            // The authored list repeats each input (its quantity, for the old per-player sets): one of each input here.
            List<CardDefinitionData> inputs = new List<CardDefinitionData>();
            HashSet<string> seenInputs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < controllerInputCards.Count; i++)
                if (seenInputs.Add(controllerInputCards[i].StableId)) inputs.Add(controllerInputCards[i]);
            List<TabletopObjectId> cardIds = new List<TabletopObjectId>(inputs.Count * ControllerCopiesPerInput);
            for (int copy = 0; copy < ControllerCopiesPerInput; copy++)
            {
                for (int i = 0; i < inputs.Count; i++)
                {
                    CardDefinitionData controllerCard = inputs[i];
                    TabletopObjectId controllerCardId = new TabletopObjectId(
                        CreateGuid(47, (seatIndex * ConsoleCardSeatStride) + (copy * 10000) + i + 1));
                    objects.Add(new GameTemplateObjectInstanceDefinition(
                        controllerCardId,
                        new ObjectDefinitionId(
                            ParseStableGuid(controllerCard.StableId, $"Controller Card '{controllerCard.DisplayName}'")),
                        TabletopObjectKind.Card,
                        TabletopPose.Default,
                        SeatId.Empty,
                        ObjectVisibility.Public,
                        false,
                        CardFace.FaceDown));
                    cardIds.Add(controllerCardId);
                    labels.Add(controllerCardId, controllerCard.DisplayName);
                }
            }

            // Shuffled on every deal.
            for (int i = cardIds.Count - 1; i > 0; i--)
            {
                int pick = randomValueSource.NextInt(0, i + 1);
                TabletopObjectId swap = cardIds[i];
                cardIds[i] = cardIds[pick];
                cardIds[pick] = swap;
            }

            memberships.Add(new GameTemplateContainerMembership(deckId, cardIds));
            return deckId;
        }

        // ABIL-DECK (owner, 2026-10-21): buying is from the table. A shared, shuffled, face-down Ability deck beside
        // the board holds every Ability that has a price, one copy per player. Empty when no Ability has a price yet.
        // It sits beside the board's left side, measured from the floor, so it stays clear of the board's frame on every
        // floor size. The clearances below place the shared Controller deck off the board's bottom-right corner.
        private const double AbilityDeckClearanceX = 1.85d; // board frame, a gap and half a deck bay, with room to spare
        private const double AbilityDeckClearanceY = 0.9d;

        private static ContainerId CreateAbilityDeck(
            GameDefinitionData gameDefinition,
            int playerCount,
            GridDefinitionData grid,
            IRandomValueSource randomValueSource,
            List<GameTemplateContainerDefinition> containers,
            List<GameTemplateContainerMembership> memberships,
            List<GameTemplateObjectInstanceDefinition> objects,
            Dictionary<TabletopObjectId, string> labels,
            TabletopPose? placed = null,
            TrapFloorFloorRecipe recipe = null,
            IReadOnlyList<TrapFloorFloorContentDefinition> floorContent = null)
        {
            List<CardDefinitionData> forSale = new List<CardDefinitionData>();
            List<CardDefinitionData> catalog = TrapFloorShop.Catalog(gameDefinition);
            for (int i = 0; i < catalog.Count; i++)
            {
                // Rules v1.151126: a card the mode leaves out (Insurance and Lasso outside Team Play) is not in the deck.
                if (TrapFloorShop.IsForSale(catalog[i]) && (recipe == null || !recipe.Excludes(catalog[i]))) forSale.Add(catalog[i]);
            }

            if (forSale.Count == 0) return ContainerId.Empty;
            // Rules v1.151126 (owner, 2026-11-15): 6 copies of every Ability the mode uses, whatever the player count.
            // Owner, 2026-11-16: the floor's Ability cards are taken out of those copies first; the rest is the Buy Phase
            // deck. Each copy keeps its own card id (the Ability and the copy number, not its place in the shuffle), so a
            // card a player carries to the next floor is the same Ability there.
            List<int> copyIds = new List<int>(forSale.Count * AbilityCopiesPerType);
            for (int copy = 0; copy < AbilityCopiesPerType; copy++)
            {
                for (int type = 0; type < forSale.Count; type++)
                {
                    if (copy < AbilityCopiesPerType - CountOnFloor(floorContent, forSale[type])) copyIds.Add((type * 100) + copy + 1);
                }
            }

            for (int i = copyIds.Count - 1; i > 0; i--)
            {
                int pick = randomValueSource.NextInt(0, i + 1);
                int swap = copyIds[i];
                copyIds[i] = copyIds[pick];
                copyIds[pick] = swap;
            }

            ContainerId deckId = new ContainerId(CreateGuid(71, 1));
            containers.Add(new GameTemplateContainerDefinition(
                deckId,
                ContainerKind.Deck,
                SeatId.Empty,
                ObjectVisibility.Public,
                0,
                true,
                placed ?? AbilityDeckPose(grid),
                pileStyle: ControllerDeckPileStyle,
                displayName: AbilityDeckName));
            List<TabletopObjectId> cardIds = new List<TabletopObjectId>(copyIds.Count);
            for (int i = 0; i < copyIds.Count; i++)
            {
                CardDefinitionData card = forSale[(copyIds[i] - 1) / 100];
                TabletopObjectId cardId = new TabletopObjectId(CreateGuid(72, copyIds[i]));
                objects.Add(new GameTemplateObjectInstanceDefinition(
                    cardId,
                    new ObjectDefinitionId(ParseStableGuid(card.StableId, $"Ability '{card.DisplayName}'")),
                    TabletopObjectKind.Card,
                    TabletopPose.Default,
                    SeatId.Empty,
                    ObjectVisibility.Public,
                    false,
                    CardFace.FaceDown));
                cardIds.Add(cardId);
                labels.Add(cardId, card.DisplayName);
            }

            memberships.Add(new GameTemplateContainerMembership(deckId, cardIds));
            return deckId;
        }

        // How many of the floor's tiles hold this Ability (rules v1.151126: those copies are not in the deck).
        private static int CountOnFloor(IReadOnlyList<TrapFloorFloorContentDefinition> floorContent, CardDefinitionData ability)
        {
            int count = 0;
            for (int i = 0; floorContent != null && i < floorContent.Count; i++)
            {
                CardDefinitionData card = floorContent[i] != null ? floorContent[i].AuthoredCard : null;
                if (card != null && string.Equals(card.StableId, ability.StableId, StringComparison.OrdinalIgnoreCase)) count++;
            }

            return count;
        }

        // D1: the names shown beside the game's piles (the cards have no backs yet).
        private const string AbilityDeckName = "ABILITIES";
        private const int AbilityCopiesPerType = 6;
        private const int ControllerCopiesPerInput = 7;
        private const string AbilityDiscardName = "ABILITY DISCARD";
        private const string ConsoleCardDeckName = "CONSOLE CARDS";
        private const string AvatarDeckName = "AVATARS";
        private const string StartingAbilitiesName = "STARTING ABILITIES";
        private const double AvatarPileStep = 1.7d; // from one pile to the next beside the Ability piles

        // D3: each seat's Avatar when it chose one before (same Avatar never twice); null where none was chosen.
        private static TrapFloorAvatarSetup[] ChooseSeatAvatars(
            IReadOnlyList<TrapFloorAvatarSetup> avatars,
            IReadOnlyList<ObjectDefinitionId> seatAvatars,
            int playerCount)
        {
            TrapFloorAvatarSetup[] chosen = new TrapFloorAvatarSetup[playerCount];
            if (seatAvatars == null) return chosen;
            for (int seat = 0; seat < playerCount && seat < seatAvatars.Count; seat++)
            {
                ObjectDefinitionId wanted = seatAvatars[seat];
                if (wanted.IsEmpty) continue;
                for (int i = 0; i < avatars.Count; i++)
                {
                    if (avatars[i].DefinitionId != wanted || Array.IndexOf(chosen, avatars[i]) >= 0) continue;
                    chosen[seat] = avatars[i];
                    break;
                }
            }

            return chosen;
        }

        /// <summary>The Avatar card of each Avatar not taken by a seat, in the order the game lists them.</summary>
        public static TabletopObjectId AvatarDeckCardId(int avatarIndex) => new TabletopObjectId(CreateGuid(43, avatarIndex + 1));

        /// <summary>D2: the shared Avatar deck (face up) and, beside it, the starting Abilities of those Avatars.</summary>
        public static ContainerId AvatarDeckId => new ContainerId(CreateGuid(71, 4));

        public static ContainerId StartingAbilitiesId => new ContainerId(CreateGuid(71, 5));

        // Owner, 2026-12-26: the per-seat Console decks (seat 1 keeps the shared deck's id) and their cards' seat part.
        private const int ConsoleCardSeatStride = 100000;

        /// <summary>The Console deck of the seat with this index (0 for the first seat).</summary>
        public static ContainerId ConsoleDeckIdFor(int seatIndex) =>
            new ContainerId(seatIndex <= 0 ? CreateGuid(71, 2) : CreateGuid(71, 20 + seatIndex));

        /// <summary>The index of the seat whose Console deck this Console Card belongs to; -1 for any other card.</summary>
        public static int ConsoleCardSeatIndex(TabletopObjectId cardId)
        {
            if (!IsConsoleCardId(cardId)) return -1;
            byte[] bytes = cardId.Value.ToByteArray();
            int index = (bytes[12] << 24) | (bytes[13] << 16) | (bytes[14] << 8) | bytes[15];
            return Math.Max(0, (index - 1) / ConsoleCardSeatStride);
        }

        /// <summary>Rules v1.151126: a Console Card (collected back into its seat's Console deck at every Buy Phase).</summary>
        public static bool IsConsoleCardId(TabletopObjectId cardId)
        {
            if (cardId.IsEmpty) return false;
            byte[] bytes = cardId.Value.ToByteArray();
            byte[] expected = CreateGuid(47, 1).ToByteArray();
            for (int i = 0; i < 12; i++)
                if (bytes[i] != expected[i]) return false; // the category part (the index is in the last 4 bytes)
            return true;
        }

        /// <summary>
        /// P8A batch 2 (R4): a card of the Ability deck itself (made with the deck; not a starting Ability, a floor
        /// prize or a Shop copy). With the card's owner (set only when it is bought) this tells a dealt card from a
        /// bought one by the table's own state.
        /// </summary>
        public static bool IsAbilityDeckCardId(TabletopObjectId cardId)
        {
            if (cardId.IsEmpty) return false;
            byte[] bytes = cardId.Value.ToByteArray();
            Guid category = CreateGuid(72, 1);
            byte[] expected = category.ToByteArray();
            for (int i = 0; i < 12; i++)
                if (bytes[i] != expected[i]) return false; // the category part (the index is in the last 4 bytes)
            return true;
        }

        /// <summary>
        /// P8A (owner, 2026-11-13: "a run keeps its Avatar and unused Abilities"): the index part of a card id this factory
        /// made in <paramref name="category"/> (44: a starting Ability from the pile, 46: one dealt beside a seat with its
        /// Avatar, 72: an Ability deck card). False for any other id.
        /// </summary>
        public static bool TryGetFactoryIndex(TabletopObjectId cardId, int category, out int index)
        {
            index = 0;
            if (cardId.IsEmpty) return false;
            byte[] bytes = cardId.Value.ToByteArray();
            byte[] expected = CreateGuid(category, 1).ToByteArray();
            for (int i = 0; i < 12; i++)
                if (bytes[i] != expected[i]) return false;
            index = (bytes[12] << 24) | (bytes[13] << 16) | (bytes[14] << 8) | bytes[15];
            return true;
        }

        /// <summary>P8A: the starting Ability number <paramref name="abilityIndex"/> dealt beside seat <paramref name="seatIndex"/> with its Avatar.</summary>
        public static TabletopObjectId SeatStartingAbilityCardId(int seatIndex, int abilityIndex) =>
            new TabletopObjectId(CreateGuid(46, (seatIndex * 100) + abilityIndex + 1));

        /// <summary>D2: the card of the Avatar at <paramref name="avatarIndex"/>'s starting Ability number <paramref name="abilityIndex"/>.</summary>
        public static TabletopObjectId StartingAbilityCardId(int avatarIndex, int abilityIndex) =>
            new TabletopObjectId(CreateGuid(44, (avatarIndex * 20) + abilityIndex + 1));

        /// <summary>D2: where this Avatar (by its card's definition) is in the game's list of Avatars; -1 when it is none.</summary>
        public static int AvatarIndexOf(GameDefinitionData definition, ObjectDefinitionId avatarDefinitionId, out int startingAbilityCount)
        {
            startingAbilityCount = 0;
            if (definition == null || avatarDefinitionId.IsEmpty) return -1;
            for (int i = 0; i < definition.Avatars.Count; i++)
            {
                AvatarDefinitionData avatar = definition.Avatars[i];
                if (avatar == null || !Guid.TryParse(avatar.StableId, out Guid id) || id != avatarDefinitionId.Value) continue;
                startingAbilityCount = avatar.StartingAbilityIds.Count;
                return i;
            }

            return -1;
        }

        // D2 (owner, 2026-11-02: "we also need to add the avatar cards as a deck"): every Avatar no seat has yet lies
        // face up in one deck beside the Ability piles, and their starting Abilities face up in a pile beside it. A
        // player picks an Avatar by putting it into their Console's Main slot; its starting Abilities then go to their
        // hand (TrapFloorCartridge.Avatars.cs). The piles continue the line from the Ability deck to its discard pile.
        // Beside the Ability deck, across the row of game piles, on the side toward the middle of the table (the row
        // itself runs from the table's edge, so a pile before or after it would leave the table or meet a Console).
        private static TabletopPose ConsoleDeckBesideAbilities(TabletopPose abilityDeckPose, TabletopPose? abilityDiscardPose)
        {
            TableCoordinate from = abilityDeckPose.Position;
            TableCoordinate next = abilityDiscardPose.HasValue
                ? abilityDiscardPose.Value.Position
                : new TableCoordinate(from.X, from.Y + AbilityDiscardAboveDeck);
            double stepX = next.X - from.X;
            double stepY = next.Y - from.Y;
            double length = Math.Sqrt((stepX * stepX) + (stepY * stepY));
            if (length < 0.01d)
            {
                stepX = 0d;
                stepY = AvatarPileStep;
            }
            else
            {
                stepX *= AvatarPileStep / length;
                stepY *= AvatarPileStep / length;
            }

            const double across = 1.35d; // a deck is taller than it is wide: a little more than one pile step
            double ax = -stepY * across;
            double ay = stepX * across;
            TableCoordinate one = new TableCoordinate(from.X + ax, from.Y + ay);
            TableCoordinate other = new TableCoordinate(from.X - ax, from.Y - ay);
            bool oneIsInward = (one.X * one.X) + (one.Y * one.Y) <= (other.X * other.X) + (other.Y * other.Y);
            return new TabletopPose(oneIsInward ? one : other, abilityDeckPose.RotationDegrees, 0, 0);
        }

        // Owner, 2026-12-26 (screenshot: P3's Console deck lay on STARTING ABILITIES): a seat's deck keeps its bay beside
        // the Console unless that bay meets one of the game's shared piles; then it slides along the Console's side
        // (toward the board first, never onto it) to the first place clear of them.
        // Centre to centre: a deck and a pile bay side by side, with room for the Consoles being moved out to the table's
        // edge after the deal (0.3 in Play mode, 2026-12-26), which takes the decks closer to the shared piles.
        private const double SeatDeckPileClearance = 2.25d;
        private const double SeatDeckBoardMargin = 0.9d; // the board's frame and half a deck

        private static TabletopPose SeatConsoleDeckPose(
            TabletopPose console,
            ConsoleLocalRect bay,
            IReadOnlyList<TableCoordinate> sharedPiles,
            TabletopBounds board)
        {
            double[] slides = { 0d, 0.5d, 1d, 1.5d, -0.5d, -1d, -1.5d };
            for (int i = 0; i < slides.Length; i++)
            {
                TabletopPose pose = ConsoleAdjacentPlacement.ToTablePose(
                    console, new ConsoleLocalRect(bay.CenterX, bay.CenterZ + slides[i], bay.Width, bay.Depth));
                if (IsClearOfSharedPiles(pose.Position, sharedPiles, board)) return pose;
            }

            return ConsoleAdjacentPlacement.ToTablePose(console, bay);
        }

        private static bool IsClearOfSharedPiles(TableCoordinate at, IReadOnlyList<TableCoordinate> sharedPiles, TabletopBounds board)
        {
            if (at.X > board.Minimum.X - SeatDeckBoardMargin && at.X < board.Maximum.X + SeatDeckBoardMargin
                && at.Y > board.Minimum.Y - SeatDeckBoardMargin && at.Y < board.Maximum.Y + SeatDeckBoardMargin)
                return false;
            for (int i = 0; i < sharedPiles.Count; i++)
            {
                double dx = at.X - sharedPiles[i].X;
                double dy = at.Y - sharedPiles[i].Y;
                if ((dx * dx) + (dy * dy) < SeatDeckPileClearance * SeatDeckPileClearance) return false;
            }

            return true;
        }

        // Where the game's shared piles lie (the Ability deck and its discard pile, the Avatar deck, the starting
        // Abilities): every placed pile no seat owns.
        private static List<TableCoordinate> PlacedSharedPiles(IReadOnlyList<GameTemplateContainerDefinition> containers)
        {
            List<TableCoordinate> piles = new List<TableCoordinate>();
            for (int i = 0; i < containers.Count; i++)
            {
                GameTemplateContainerDefinition container = containers[i];
                if (!container.HasTabletopPose || !container.OwnerSeatId.IsEmpty) continue;
                if (container.Kind == ContainerKind.Deck || container.Kind == ContainerKind.DiscardPile || container.Kind == ContainerKind.Stack)
                    piles.Add(container.TabletopPose.Position);
            }

            return piles;
        }

        private static void CreateAvatarPiles(
            IReadOnlyList<TrapFloorAvatarSetup> avatars,
            TrapFloorAvatarSetup[] seatAvatar,
            TabletopPose abilityDeckPose,
            TabletopPose? abilityDiscardPose,
            List<GameTemplateContainerDefinition> containers,
            List<GameTemplateContainerMembership> memberships,
            List<GameTemplateObjectInstanceDefinition> objects,
            Dictionary<TabletopObjectId, string> labels)
        {
            TableCoordinate from = abilityDeckPose.Position;
            TableCoordinate last = abilityDiscardPose.HasValue
                ? abilityDiscardPose.Value.Position
                : new TableCoordinate(from.X, from.Y + AbilityDiscardAboveDeck);
            double stepX = last.X - from.X;
            double stepY = last.Y - from.Y;
            double length = Math.Sqrt((stepX * stepX) + (stepY * stepY));
            if (length < 0.01d)
            {
                stepX = 0d;
                stepY = AvatarPileStep;
            }
            else
            {
                stepX *= AvatarPileStep / length;
                stepY *= AvatarPileStep / length;
            }

            float yaw = abilityDeckPose.RotationDegrees;
            TabletopPose avatarPose = new TabletopPose(new TableCoordinate(last.X + stepX, last.Y + stepY), yaw, 0, 0);
            TabletopPose startingPose = new TabletopPose(new TableCoordinate(last.X + (2d * stepX), last.Y + (2d * stepY)), yaw, 0, 0);

            List<TabletopObjectId> avatarCards = new List<TabletopObjectId>(avatars.Count);
            List<TabletopObjectId> startingCards = new List<TabletopObjectId>(avatars.Count);
            for (int i = 0; i < avatars.Count; i++)
            {
                TrapFloorAvatarSetup avatar = avatars[i];
                if (Array.IndexOf(seatAvatar, avatar) >= 0) continue; // a seat already has it
                TabletopObjectId cardId = AvatarDeckCardId(i);
                objects.Add(new GameTemplateObjectInstanceDefinition(
                    cardId,
                    avatar.DefinitionId,
                    TabletopObjectKind.Card,
                    TabletopPose.Default,
                    SeatId.Empty,
                    ObjectVisibility.Public,
                    false,
                    CardFace.FaceUp));
                labels.Add(cardId, avatar.DisplayName);
                avatarCards.Add(cardId);
                for (int a = 0; a < avatar.StartingAbilities.Count; a++)
                {
                    CardDefinitionData ability = avatar.StartingAbilities[a];
                    TabletopObjectId abilityId = new TabletopObjectId(CreateGuid(44, (i * 20) + a + 1));
                    objects.Add(new GameTemplateObjectInstanceDefinition(
                        abilityId,
                        new ObjectDefinitionId(ParseStableGuid(ability.StableId, $"Ability '{ability.DisplayName}'")),
                        TabletopObjectKind.Card,
                        TabletopPose.Default,
                        SeatId.Empty,
                        ObjectVisibility.Public,
                        false,
                        CardFace.FaceUp));
                    labels.Add(abilityId, ability.DisplayName);
                    startingCards.Add(abilityId);
                }
            }

            containers.Add(new GameTemplateContainerDefinition(
                AvatarDeckId,
                ContainerKind.Deck,
                SeatId.Empty,
                ObjectVisibility.Public,
                0,
                true,
                avatarPose,
                displayName: AvatarDeckName));
            memberships.Add(new GameTemplateContainerMembership(AvatarDeckId, avatarCards));
            containers.Add(new GameTemplateContainerDefinition(
                StartingAbilitiesId,
                ContainerKind.Deck,
                SeatId.Empty,
                ObjectVisibility.Public,
                0,
                true,
                startingPose,
                displayName: StartingAbilitiesName));
            memberships.Add(new GameTemplateContainerMembership(StartingAbilitiesId, startingCards));
        }

        private static TabletopPose AbilityDeckPose(GridDefinitionData grid)
        {
            TabletopBounds board = CreateBoardBounds(grid);
            return new TabletopPose(
                new TableCoordinate(
                    board.Minimum.X - AbilityPilesClearanceX,
                    board.Center.Y),
                0f,
                0,
                0);
        }

        // The game data with the floor's smaller grid (same cell size and centre); everything else is unchanged.
        // BOARD-2 (owner, 2026-10-30): a floor with an odd number of rows and columns taken out lies half a space toward
        // its first column and row, so its tiles land on the first floor's spaces (the board's spaces stay put).
        private static GameDefinitionData WithFloorGrid(GameDefinitionData data, int floorIndex, TableCoordinate? center = null)
        {
            GridDefinitionData grid = data.Grid;
            double half = (floorIndex % 2) * 0.5d;
            GridDefinitionData floorGrid = new GridDefinitionData(
                grid.StableId,
                grid.Rows - floorIndex,
                grid.Columns - floorIndex,
                grid.CellWidth,
                grid.CellHeight,
                grid.HorizontalSpacing,
                grid.VerticalSpacing,
                (center.HasValue ? center.Value.X : grid.OriginX) - (half * grid.ColumnPitch), // LAYOUT-1: where the players put it
                (center.HasValue ? center.Value.Y : grid.OriginY) - (half * grid.RowPitch),
                grid.LayoutMetadata);
            return new GameDefinitionData(
                data.StableId,
                data.DisplayName,
                data.ManualRules,
                data.MinimumPlayers,
                data.MaximumPlayers,
                floorGrid,
                data.Cards,
                data.ContentSets,
                data.Avatars,
                data.Modes,
                data.DefaultModeStableId,
                data.Console,
                data.InputVocabulary,
                data.ControllerConfiguration,
                data.ControllerMappingKind,
                data.PresentationReference,
                data.AssistanceConfiguration,
                data.RuleSettings);
        }

        private static IReadOnlyList<CardDefinitionData> Shuffled(
            IReadOnlyList<CardDefinitionData> cards,
            IRandomValueSource randomValueSource)
        {
            List<CardDefinitionData> shuffled = new List<CardDefinitionData>(cards);
            for (int i = shuffled.Count - 1; i > 0; i--)
            {
                int pick = randomValueSource.NextInt(0, i + 1);
                CardDefinitionData swap = shuffled[i];
                shuffled[i] = shuffled[pick];
                shuffled[pick] = swap;
            }

            return shuffled;
        }

        public static TrapFloorTemplateDefinition CreateStandardFourPlayer(
            IRandomValueSource randomValueSource,
            TrapFloorStage03Configuration stage03Configuration,
            GameDefinitionData gameDefinition)
        {
            if (stage03Configuration == null) throw new ArgumentNullException(nameof(stage03Configuration));
            TrapFloorTemplateDefinition template = CreateStandardFourPlayer(randomValueSource, gameDefinition);
            if (template.ActiveMode.RequiredKeyCount != stage03Configuration.RequiredKeyCount)
            {
                throw new ArgumentException(
                    "Legacy required-Key configuration does not match the authored active Mode.",
                    nameof(stage03Configuration));
            }

            return template;
        }

        /// <summary>PLACE-1: the fewest players this game can be dealt for (the authored minimum, at least 1).</summary>
        public static int MinimumPlayerCount(GameDefinitionData definition) =>
            Math.Max(1, Math.Min(definition?.MinimumPlayers ?? StandardPlayerCount, StandardPlayerCount));

        /// <summary>PLACE-1: the most players this game can be dealt for (the authored maximum, at most the seats).</summary>
        public static int MaximumPlayerCount(GameDefinitionData definition) =>
            Math.Max(MinimumPlayerCount(definition), Math.Min(definition?.MaximumPlayers ?? StandardPlayerCount, StandardPlayerCount));

        // The template's own layout first (the validator looks it up), then the built-in presets.
        private static PlayerLayoutDefinition[] CatalogLayouts(PlayerLayoutDefinition playerLayout)
        {
            return playerLayout == PlayerLayoutPresets.StandardFourPlayer
                ? new[] { PlayerLayoutPresets.StandardFourPlayer, PlayerLayoutPresets.CompactFourPlayer, PlayerLayoutPresets.EightPlayer }
                : new[] { playerLayout, PlayerLayoutPresets.StandardFourPlayer, PlayerLayoutPresets.CompactFourPlayer, PlayerLayoutPresets.EightPlayer };
        }

        private static InvalidOperationException MissingAuthoredDefinition()
        {
            return new InvalidOperationException(
                "Trap Floor Template construction requires an authored Game Definition. The former C# content fallback has been removed.");
        }

        private static ModeDefinitionData ValidateAndResolveMode(
            GameDefinitionData definition,
            string selectedModeStableId,
            int playerCount)
        {
            if (definition.Grid == null)
                throw new ArgumentException("Trap Floor requires an authored Grid Definition.", nameof(definition));
            if (definition.Console == null)
                throw new ArgumentException("Trap Floor requires an authored Console Configuration.", nameof(definition));
            if (playerCount < MinimumPlayerCount(definition) || playerCount > MaximumPlayerCount(definition))
            {
                throw new ArgumentException(
                    $"Trap Floor cannot be dealt for {playerCount} Players: the authored range is {definition.MinimumPlayers}-{definition.MaximumPlayers} and the layout has {StandardPlayerCount} seats.",
                    nameof(definition));
            }

            string modeId = string.IsNullOrWhiteSpace(selectedModeStableId)
                ? definition.DefaultModeStableId
                : selectedModeStableId;
            if (string.IsNullOrWhiteSpace(modeId) || !definition.TryGetMode(modeId, out ModeDefinitionData mode))
            {
                throw new ArgumentException(
                    $"Trap Floor active Mode '{modeId}' is not present in the authored Game Definition.",
                    nameof(definition));
            }

            return mode;
        }

        // Draws every floor group (content sets with the floor role) at random, then checks the whole floor.
        // A floor.count.<set> rule setting overrides a group's authored count. The floor.placement setting
        // ("pattern", doc 18 §15.7) is not read yet; until G2 every floor is placed at random.
        private static IReadOnlyList<TrapFloorFloorContentDefinition> ResolveFloorContent(
            GameDefinitionData gameDefinition,
            ModeDefinitionData activeMode,
            GridDefinitionData grid,
            IRandomValueSource randomValueSource,
            bool scaleToGrid,
            TrapFloorFloorRecipe recipe = null)
        {
            List<TrapFloorFloorContentDefinition> drawn = new List<TrapFloorFloorContentDefinition>(grid.CellCount);
            List<FloorGroupDraw> groups = new List<FloorGroupDraw>();
            for (int setIndex = 0; setIndex < gameDefinition.ContentSets.Count; setIndex++)
            {
                GameContentSetData contentSet = gameDefinition.ContentSets[setIndex];
                if (!string.Equals(contentSet.Role, FloorContentRole, StringComparison.OrdinalIgnoreCase)) continue;
                List<TrapFloorFloorContentDefinition> pool = ExpandFloorGroup(gameDefinition, contentSet);
                groups.Add(new FloorGroupDraw(
                    contentSet,
                    pool,
                    ResolveFloorDrawCount(gameDefinition, activeMode, contentSet, pool.Count)));
            }

            int requiredKeys = recipe != null ? recipe.RequiredKeys : activeMode.RequiredKeyCount;
            if (recipe != null)
            {
                // Owner, 2026-11-04 (rules document): the mode sets each floor's Keys and whether it has a Secret Exit.
                for (int i = 0; i < groups.Count; i++)
                {
                    FloorGroupDraw group = groups[i];
                    if (group.Kind != FloorGroupKind.Exits || recipe.SecretExit) continue;
                    group.Pool.RemoveAll(content => !TrapFloorObjectiveUseCase.IsGrandExit(content));
                    group.Count = Math.Min(group.Count, group.Pool.Count);
                }
            }

            if (recipe != null)
            {
                for (int i = 0; i < groups.Count; i++)
                {
                    // Rules v1.151126: the Copper Key is only on Free for all and Survival floors.
                    if (groups[i].Kind == FloorGroupKind.Keys && !recipe.CopperKey)
                    {
                        groups[i].Pool.RemoveAll(content => IsCopperKey(content));
                        groups[i].Count = Math.Min(groups[i].Count, groups[i].MaximumCount);
                    }

                    if (groups[i].Kind != FloorGroupKind.Other) continue;
                    if (!string.IsNullOrEmpty(recipe.ExcludedTag))
                    {
                        groups[i].Pool.RemoveAll(content => recipe.Excludes(content.AuthoredCard)); // Free for all: no Lasso
                    }

                    groups[i].Weight = recipe.WeightFor(groups[i].FirstCategory);
                }
            }

            // Owner, 2026-11-17 (doc 19 §18): the rule set's floor deck for this size and difficulty (editable as a house
            // rule) replaces the built-in rulebook row.
            TrapFloorFloorRecipe builtInRecipe = recipe;
            if (recipe != null && recipe.HasExactDeck && !recipe.HasTileCounts)
                recipe = WithFloorDeckRule(gameDefinition, activeMode.StableId, grid, groups, recipe);
            bool deckRule = !ReferenceEquals(recipe, builtInRecipe);
            if (deckRule && !FloorDeckFitsGroups(groups, recipe, grid, out string deckProblem))
            {
                if (strictFloorDeckRules) throw new InvalidOperationException(deckProblem);
                recipe = builtInRecipe; // a saved house rule that no longer fits: the built-in deck is dealt
                deckRule = false;
            }

            // Rules v1.151126 (owner, 2026-11-16): the rulebook's exact deck for the mode, difficulty and floor size,
            // when it fits this grid; a players' floor deck, or a grid it does not fit, keeps the scaled mix.
            bool exactDeck = recipe != null && recipe.HasExactDeck && !recipe.HasTileCounts
                && TryApplyExactDeck(groups, recipe, grid.CellCount);
            if (deckRule && !exactDeck)
            {
                if (strictFloorDeckRules)
                {
                    throw new InvalidOperationException(
                        $"The {grid.Columns}x{grid.Rows} floor deck {recipe.ExactFriends}/{recipe.ExactAbilities}/{recipe.ExactFallTraps} "
                        + "cannot be dealt with this game's floor cards.");
                }

                recipe = builtInRecipe;
                exactDeck = TryApplyExactDeck(groups, recipe, grid.CellCount);
            }
            if (!exactDeck && (scaleToGrid || recipe != null))
                ScaleFloorDrawCounts(groups, grid.CellCount, requiredKeys, recipe != null ? recipe.KeyCount : -1);
            bool ownFloorDeck = recipe != null && recipe.HasTileCounts;
            int otherCells = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                if (ownFloorDeck && groups[i].Kind == FloorGroupKind.Other)
                {
                    otherCells += groups[i].Count; // the players' floor deck fills these cells instead
                    continue;
                }

                if (exactDeck && groups[i].Kind == FloorGroupKind.Other && groups[i].FirstCategory == TrapFloorFloorContentCategory.Trap)
                {
                    DrawExactTraps(groups[i].ContentSet, groups[i].Pool, groups[i].Count, recipe.ExactFallTraps, randomValueSource, drawn);
                    continue;
                }

                if (recipe != null && recipe.CopperKey && groups[i].Kind == FloorGroupKind.Keys && groups[i].Count > 0)
                {
                    // Rules v1.151126: exactly 1 of the floor's Keys is the Copper Key; the others are drawn from the rest.
                    TrapFloorFloorContentDefinition copper = groups[i].Pool.Find(content => IsCopperKey(content));
                    if (copper != null)
                    {
                        drawn.Add(copper);
                        groups[i].Pool.RemoveAll(content => IsCopperKey(content));
                        DrawFloorGroup(groups[i].ContentSet, groups[i].Pool, groups[i].Count - 1, randomValueSource, drawn);
                        continue;
                    }
                }

                DrawFloorGroup(groups[i].ContentSet, groups[i].Pool, groups[i].Count, randomValueSource, drawn);
            }

            if (ownFloorDeck) AddOwnFloorTiles(gameDefinition, recipe, otherCells, drawn);

            int groupCount = groups.Count;
            if (groupCount == 0)
            {
                throw new ArgumentException(
                    $"Trap Floor requires at least one authored content set with role '{FloorContentRole}'.",
                    nameof(gameDefinition));
            }

            int keyCount = 0;
            int exitCount = 0;
            for (int i = 0; i < drawn.Count; i++)
            {
                if (drawn[i].Category == TrapFloorFloorContentCategory.Key) keyCount++;
                if (drawn[i].Category == TrapFloorFloorContentCategory.SecretExit) exitCount++;
            }

            if (drawn.Count != grid.CellCount)
            {
                throw new ArgumentException(
                    $"Trap Floor Grid '{grid.StableId}' has {grid.CellCount} cells, but the floor groups draw "
                    + $"{drawn.Count} Floor Cards. Change the groups' draw counts (or the floor.count rules) so they add up to {grid.CellCount}.",
                    nameof(gameDefinition));
            }

            if (requiredKeys > keyCount)
            {
                throw new ArgumentException(
                    $"Trap Floor Mode '{activeMode.DisplayName}' requires {requiredKeys} Keys, "
                    + $"but the floor groups draw {keyCount}.",
                    nameof(gameDefinition));
            }

            if (exitCount < 1)
            {
                throw new ArgumentException(
                    "Trap Floor's floor groups must draw at least one SecretExit Card.",
                    nameof(gameDefinition));
            }

            return drawn;
        }

        private enum FloorGroupKind
        {
            Other = 0,
            Keys = 1,
            Exits = 2,
        }

        private sealed class FloorGroupDraw
        {
            public FloorGroupDraw(GameContentSetData contentSet, List<TrapFloorFloorContentDefinition> pool, int count)
            {
                ContentSet = contentSet;
                Pool = pool;
                Count = count;
                BaseCount = count;
                Kind = KindOf(pool);
                Weight = 1d;
            }

            // The difficulty's share for this group (Other groups only).
            public double Weight { get; set; }

            public TrapFloorFloorContentCategory FirstCategory => Pool.Count > 0 ? Pool[0].Category : TrapFloorFloorContentCategory.Trap;

            public GameContentSetData ContentSet { get; }
            public List<TrapFloorFloorContentDefinition> Pool { get; }
            public int Count { get; set; }
            public int BaseCount { get; }
            public FloorGroupKind Kind { get; }
            public int MaximumCount => ContentSet.AllowRepeats ? int.MaxValue : Pool.Count;

            private static FloorGroupKind KindOf(List<TrapFloorFloorContentDefinition> pool)
            {
                if (pool.Count == 0) return FloorGroupKind.Other;
                TrapFloorFloorContentCategory first = pool[0].Category;
                for (int i = 1; i < pool.Count; i++)
                {
                    if (pool[i].Category != first) return FloorGroupKind.Other;
                }

                return first == TrapFloorFloorContentCategory.Key
                    ? FloorGroupKind.Keys
                    : first == TrapFloorFloorContentCategory.SecretExit
                        ? FloorGroupKind.Exits
                        : FloorGroupKind.Other;
            }
        }

        // FLOORS-1 (owner, 2026-10-21: "same mix, scaled"): a smaller floor keeps every Exit, scales the Keys but
        // never below the mode's Key count, and shares the remaining cells among the other groups in proportion
        // (largest remainder), so the counts add up to the floor's cells.
        // exactKeys (0 or more): the floor holds exactly that many Keys (the mode's floor recipe), instead of scaling.
        private static void ScaleFloorDrawCounts(List<FloorGroupDraw> groups, int cellCount, int requiredKeys, int exactKeys = -1)
        {
            int baseTotal = 0;
            for (int i = 0; i < groups.Count; i++) baseTotal += groups[i].BaseCount;
            if (baseTotal == 0 || (baseTotal == cellCount && exactKeys < 0)) return;
            double ratio = cellCount / (double)baseTotal;

            int fixedTotal = 0;
            int keys = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                FloorGroupDraw group = groups[i];
                if (group.Kind == FloorGroupKind.Exits)
                {
                    fixedTotal += group.Count;
                }
                else if (group.Kind == FloorGroupKind.Keys)
                {
                    group.Count = exactKeys >= 0
                        ? Math.Min(group.MaximumCount, Math.Max(0, exactKeys - keys))
                        : Math.Min(group.BaseCount, (int)Math.Round(group.BaseCount * ratio, MidpointRounding.AwayFromZero));
                    keys += group.Count;
                }
            }

            for (int i = 0; i < groups.Count && keys < requiredKeys; i++)
            {
                FloorGroupDraw group = groups[i];
                while (group.Kind == FloorGroupKind.Keys && keys < requiredKeys && group.Count < group.MaximumCount)
                {
                    group.Count++;
                    keys++;
                }
            }

            fixedTotal += keys;
            int remaining = cellCount - fixedTotal;
            int otherBase = 0;
            double weightedBase = 0d;
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].Kind != FloorGroupKind.Other) continue;
                otherBase += groups[i].BaseCount;
                weightedBase += groups[i].BaseCount * groups[i].Weight;
            }

            if (remaining < 0 || (remaining > 0 && otherBase == 0))
            {
                throw new ArgumentException(
                    $"A floor of {cellCount} tiles cannot hold the Exits and Keys ({fixedTotal}) with the other tiles in proportion.");
            }

            double[] leftOver = new double[groups.Count];
            int assigned = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                FloorGroupDraw group = groups[i];
                leftOver[i] = -1d;
                if (group.Kind != FloorGroupKind.Other) continue;
                double exact = weightedBase <= 0d ? 0d : remaining * (group.BaseCount * group.Weight / weightedBase);
                group.Count = Math.Min(group.MaximumCount, (int)Math.Floor(exact));
                leftOver[i] = exact - group.Count;
                assigned += group.Count;
            }

            while (assigned < remaining)
            {
                int best = -1;
                for (int i = 0; i < groups.Count; i++)
                {
                    FloorGroupDraw group = groups[i];
                    if (group.Kind != FloorGroupKind.Other || group.Count >= group.MaximumCount) continue;
                    if (best < 0
                        || leftOver[i] > leftOver[best]
                        || (leftOver[i] == leftOver[best] && group.BaseCount > groups[best].BaseCount))
                    {
                        best = i;
                    }
                }

                if (best < 0)
                {
                    throw new ArgumentException($"The floor groups cannot fill a floor of {cellCount} tiles.");
                }

                groups[best].Count++;
                leftOver[best] = -1d;
                assigned++;
            }
        }

        /// <summary>The rule setting key of a floor's deck: "floor.deck.6x6".</summary>
        public static string FloorDeckKey(int columns, int rows) =>
            RuleSettingKeys.FloorDeckPrefix + columns.ToString(CultureInfo.InvariantCulture) + "x" + rows.ToString(CultureInfo.InvariantCulture);

        // Owner, 2026-11-17: the floor deck rule ("Friends/Abilities/Fall Traps"; Traps fill the rest after the Keys and
        // Exits) for this grid and mode, as the recipe's exact deck. Unchanged when there is none or it does not fit
        // (CheckFloorDeckRules refuses such a rule before it is used).
        private static TrapFloorFloorRecipe WithFloorDeckRule(
            GameDefinitionData gameDefinition,
            string modeStableId,
            GridDefinitionData grid,
            List<FloorGroupDraw> groups,
            TrapFloorFloorRecipe recipe)
        {
            if (!gameDefinition.TryGetRuleSetting(FloorDeckKey(grid.Columns, grid.Rows), modeStableId, out string raw)
                || !RuleSettingKeys.TryParseFloorDeck(raw, out int friends, out int abilities, out int fallTraps))
            {
                return recipe;
            }

            int exits = 0;
            for (int i = 0; i < groups.Count; i++)
            {
                if (groups[i].Kind == FloorGroupKind.Exits) exits += groups[i].Count;
            }

            int traps = grid.CellCount - exits - recipe.KeyCount - friends - abilities;
            return traps < fallTraps ? recipe : recipe.WithExactDeck(friends, abilities, traps, fallTraps);
        }

        // Set while a floor deck rule is being checked (CheckSetUp): a rule that cannot be dealt throws. Otherwise (a
        // saved house rule that no longer fits) the built-in deck is dealt.
        [ThreadStatic] private static bool strictFloorDeckRules;

        /// <summary>Owner, 2026-11-17: runs <paramref name="setUp"/> so a floor deck rule that cannot be dealt throws.</summary>
        public static void CheckFloorDeckDeal(Action setUp)
        {
            if (setUp == null) return;
            bool was = strictFloorDeckRules;
            strictFloorDeckRules = true;
            try
            {
                setUp();
            }
            finally
            {
                strictFloorDeckRules = was;
            }
        }

        // Owner, 2026-11-17: false (and why) when a floor deck rule asks for more Friends or Abilities than the game's
        // floor cards hold.
        private static bool FloorDeckFitsGroups(
            List<FloorGroupDraw> groups,
            TrapFloorFloorRecipe recipe,
            GridDefinitionData grid,
            out string problem)
        {
            problem = null;
            for (int i = 0; i < groups.Count; i++)
            {
                FloorGroupDraw group = groups[i];
                if (group.Kind != FloorGroupKind.Other) continue;
                bool friends = group.FirstCategory == TrapFloorFloorContentCategory.Friend;
                bool abilities = group.FirstCategory == TrapFloorFloorContentCategory.Ability;
                int wanted = friends ? recipe.ExactFriends : abilities ? recipe.ExactAbilities : 0;
                if ((!friends && !abilities) || wanted <= group.MaximumCount) continue;
                problem = $"The {grid.Columns}x{grid.Rows} floor deck asks for {wanted} {(friends ? "Friends" : "Abilities")}, "
                    + $"but the game has only {group.MaximumCount} {(friends ? "Friend" : "Ability")} cards for the floor.";
                return false;
            }

            return true;
        }

        /// <summary>
        /// Owner, 2026-11-17: throws when a floor deck rule for this mode does not read or cannot fit its floor with up
        /// to <paramref name="mostKeys"/> Keys and 2 Exits (the Traps left must hold the Fall Traps).
        /// </summary>
        public static void CheckFloorDeckRules(GameDefinitionData gameDefinition, string modeStableId, int mostKeys)
        {
            if (gameDefinition == null) return;
            IReadOnlyList<RuleSettingValue> settings = gameDefinition.RuleSettings;
            for (int i = 0; i < settings.Count; i++)
            {
                RuleSettingValue setting = settings[i];
                if (!setting.Key.StartsWith(RuleSettingKeys.FloorDeckPrefix, StringComparison.Ordinal)
                    || !setting.AppliesToMode(modeStableId))
                {
                    continue;
                }

                string size = setting.Key.Substring(RuleSettingKeys.FloorDeckPrefix.Length);
                string[] sides = size.Split('x');
                if (sides.Length != 2
                    || !int.TryParse(sides[0], NumberStyles.None, CultureInfo.InvariantCulture, out int columns)
                    || !int.TryParse(sides[1], NumberStyles.None, CultureInfo.InvariantCulture, out int rows))
                {
                    throw new InvalidOperationException($"The floor deck rule '{setting.Key}' names no floor size like 6x6.");
                }

                if (!RuleSettingKeys.TryParseFloorDeck(setting.Value, out int friends, out int abilities, out int fallTraps))
                {
                    throw new InvalidOperationException(
                        $"The {size} floor deck '{setting.Value}' must be Friends/Abilities/Fall Traps, for example 4/10/4.");
                }

                int traps = columns * rows - mostKeys - 2 - friends - abilities;
                if (traps < fallTraps)
                {
                    throw new InvalidOperationException(
                        $"The {size} floor deck {setting.Value} does not fit: {columns * rows} tiles hold up to {mostKeys} Keys and 2 Exits, "
                        + $"so Friends and Abilities leave {Math.Max(0, traps)} Traps, fewer than the {fallTraps} Fall Traps.");
                }
            }
        }

        // Rules v1.151126: sets every group to the rulebook's exact deck (Keys from the recipe, the Exits the mode
        // keeps, then Friends, floor Abilities and Traps). Nothing changes, and false comes back, when the counts do
        // not add up to this grid's cells or a group cannot hold its count (a grid or game the rulebook does not
        // cover), so the scaled mix is used instead.
        private static bool TryApplyExactDeck(List<FloorGroupDraw> groups, TrapFloorFloorRecipe recipe, int cellCount)
        {
            int[] counts = new int[groups.Count];
            int total = 0;
            int keys = 0;
            bool trapGroup = false;
            for (int i = 0; i < groups.Count; i++)
            {
                FloorGroupDraw group = groups[i];
                int count;
                if (group.Kind == FloorGroupKind.Exits)
                {
                    count = group.Count;
                }
                else if (group.Kind == FloorGroupKind.Keys)
                {
                    count = Math.Min(group.MaximumCount, Math.Max(0, recipe.KeyCount - keys));
                    keys += count;
                }
                else
                {
                    switch (group.FirstCategory)
                    {
                        case TrapFloorFloorContentCategory.Trap:
                            if (trapGroup) return false; // the rulebook's Trap count needs one Trap group
                            trapGroup = true;
                            count = recipe.ExactTraps; // drawn with repeats when the Traps run out (DrawExactTraps)
                            break;
                        case TrapFloorFloorContentCategory.Ability:
                            count = recipe.ExactAbilities;
                            if (count > group.MaximumCount) return false;
                            break;
                        case TrapFloorFloorContentCategory.Friend:
                            count = recipe.ExactFriends;
                            if (count > group.MaximumCount) return false;
                            break;
                        default:
                            return false;
                    }

                    if (count > 0 && group.Pool.Count == 0) return false;
                }

                counts[i] = count;
                total += count;
            }

            if (total != cellCount || keys != recipe.KeyCount || (!trapGroup && recipe.ExactTraps > 0)) return false;
            for (int i = 0; i < groups.Count; i++) groups[i].Count = counts[i];
            return true;
        }

        // Rules v1.151126: the floor's Traps with exactly fallTraps Fall Traps; the rest are the other Traps at random.
        // Each kind is drawn without repeats until its copies run out, then from all its copies again, so a floor can
        // hold more Traps than the cards authored (27 on a 6×6 Hard floor). No Fall card authored: every Trap at random.
        private static void DrawExactTraps(
            GameContentSetData contentSet,
            List<TrapFloorFloorContentDefinition> pool,
            int drawCount,
            int fallTraps,
            IRandomValueSource randomValueSource,
            List<TrapFloorFloorContentDefinition> drawn)
        {
            List<TrapFloorFloorContentDefinition> falls = new List<TrapFloorFloorContentDefinition>();
            List<TrapFloorFloorContentDefinition> others = new List<TrapFloorFloorContentDefinition>();
            for (int i = 0; i < pool.Count; i++)
            {
                if (pool[i].TrapEffect == TrapFloorTrapEffectCategory.EliminateForCurrentRound) falls.Add(pool[i]);
                else others.Add(pool[i]);
            }

            int fall = falls.Count == 0 ? 0 : Math.Min(Math.Max(0, fallTraps), drawCount);
            DrawCycling(contentSet, falls, fall, randomValueSource, drawn);
            DrawCycling(contentSet, others.Count > 0 ? others : falls, drawCount - fall, randomValueSource, drawn);
        }

        private static void DrawCycling(
            GameContentSetData contentSet,
            List<TrapFloorFloorContentDefinition> pool,
            int drawCount,
            IRandomValueSource randomValueSource,
            List<TrapFloorFloorContentDefinition> drawn)
        {
            if (drawCount <= 0) return;
            if (pool.Count == 0)
            {
                throw new ArgumentException(
                    $"Trap Floor floor group '{contentSet.StableId}' has no cards to draw {drawCount} from.");
            }

            int next = 0;
            for (int i = 0; i < drawCount; i++)
            {
                if (next >= pool.Count) next = 0; // every copy used: start a new pass over all of them
                int pick = randomValueSource.NextInt(next, pool.Count);
                TrapFloorFloorContentDefinition swap = pool[next];
                pool[next] = pool[pick];
                pool[pick] = swap;
                drawn.Add(pool[next]);
                next++;
            }
        }

        // The players' floor deck (card ID to copies) scaled to the cells left after the Keys and Exits, by largest
        // remainder, so the floor is always full. A card that is not in the game is skipped.
        private static void AddOwnFloorTiles(
            GameDefinitionData gameDefinition,
            TrapFloorFloorRecipe recipe,
            int cells,
            List<TrapFloorFloorContentDefinition> drawn)
        {
            IReadOnlyDictionary<string, int> tileCounts = recipe.TileCounts;
            List<TrapFloorFloorContentDefinition> contents = new List<TrapFloorFloorContentDefinition>();
            List<int> copies = new List<int>();
            int total = 0;
            foreach (KeyValuePair<string, int> entry in tileCounts)
            {
                if (entry.Value <= 0
                    || !gameDefinition.TryGetCard(entry.Key, out CardDefinitionData card)
                    || recipe.Excludes(card))
                {
                    continue;
                }

                contents.Add(new TrapFloorFloorContentDefinition(card));
                copies.Add(entry.Value);
                total += entry.Value;
            }

            if (total == 0 || cells <= 0)
            {
                if (cells > 0) throw new ArgumentException("Your floor deck has no Trap, Friend or Ability cards of this game.");
                return;
            }

            int[] counts = new int[contents.Count];
            double[] leftOver = new double[contents.Count];
            int assigned = 0;
            for (int i = 0; i < contents.Count; i++)
            {
                double exact = cells * (copies[i] / (double)total);
                counts[i] = (int)Math.Floor(exact);
                leftOver[i] = exact - counts[i];
                assigned += counts[i];
            }

            while (assigned < cells)
            {
                int best = 0;
                for (int i = 1; i < contents.Count; i++)
                {
                    if (leftOver[i] > leftOver[best]) best = i;
                }

                counts[best]++;
                leftOver[best] = -1d;
                assigned++;
            }

            for (int i = 0; i < contents.Count; i++)
            {
                for (int c = 0; c < counts[i]; c++) drawn.Add(contents[i]);
            }
        }

        // The group's pool: every card once per copy (its quantity).
        private static List<TrapFloorFloorContentDefinition> ExpandFloorGroup(
            GameDefinitionData gameDefinition,
            GameContentSetData contentSet)
        {
            List<TrapFloorFloorContentDefinition> pool = new List<TrapFloorFloorContentDefinition>();
            for (int i = 0; i < contentSet.CardDefinitionIds.Count; i++)
            {
                string cardId = contentSet.CardDefinitionIds[i];
                if (!gameDefinition.TryGetCard(cardId, out CardDefinitionData card))
                {
                    throw new ArgumentException(
                        $"Trap Floor floor group '{contentSet.StableId}' references missing Card Definition '{cardId}'.",
                        nameof(gameDefinition));
                }

                TrapFloorFloorContentDefinition content = new TrapFloorFloorContentDefinition(card);
                for (int copyIndex = 0; copyIndex < card.Quantity; copyIndex++) pool.Add(content);
            }

            return pool;
        }

        private static int ResolveFloorDrawCount(
            GameDefinitionData gameDefinition,
            ModeDefinitionData activeMode,
            GameContentSetData contentSet,
            int poolCount)
        {
            int count = contentSet.DrawCount > 0 ? contentSet.DrawCount : poolCount;
            if (gameDefinition.TryGetRuleSetting(
                    RuleSettingKeys.FloorCountPrefix + contentSet.StableId,
                    activeMode.StableId,
                    out string ruled)
                && int.TryParse(ruled, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ruledCount)
                && ruledCount >= 0)
            {
                count = ruledCount;
            }

            return count;
        }

        // Without repeats the group is partly shuffled and its first cards taken; with repeats every draw picks
        // from the whole pool again.
        internal const string CopperKeyTag = "copper-key";

        private static bool IsCopperKey(TrapFloorFloorContentDefinition content)
        {
            IReadOnlyList<string> tags = content != null && content.AuthoredCard != null ? content.AuthoredCard.Tags : null;
            for (int i = 0; tags != null && i < tags.Count; i++)
            {
                if (string.Equals(tags[i], CopperKeyTag, StringComparison.OrdinalIgnoreCase)) return true;
            }

            return false;
        }

        private static void DrawFloorGroup(
            GameContentSetData contentSet,
            List<TrapFloorFloorContentDefinition> pool,
            int drawCount,
            IRandomValueSource randomValueSource,
            List<TrapFloorFloorContentDefinition> drawn)
        {
            if (drawCount == 0) return;
            if (pool.Count == 0)
            {
                throw new ArgumentException(
                    $"Trap Floor floor group '{contentSet.StableId}' has no cards to draw {drawCount} from.");
            }

            if (contentSet.AllowRepeats)
            {
                for (int i = 0; i < drawCount; i++) drawn.Add(pool[randomValueSource.NextInt(0, pool.Count)]);
                return;
            }

            if (drawCount > pool.Count)
            {
                throw new ArgumentException(
                    $"Trap Floor floor group '{contentSet.StableId}' holds {pool.Count} cards, so it cannot draw "
                    + $"{drawCount} without repeats.");
            }

            for (int i = 0; i < drawCount; i++)
            {
                int pick = randomValueSource.NextInt(i, pool.Count);
                TrapFloorFloorContentDefinition swap = pool[i];
                pool[i] = pool[pick];
                pool[pick] = swap;
                drawn.Add(pool[i]);
            }
        }

        // Every Avatar with its starting Abilities (doc 18 §15.9); the pairing is data on each Avatar.
        // Owner, 2026-11-15 (rules v1.151126): starting Abilities only in a difficulty that gives them (Easy); the
        // others deal every Avatar without one.
        private static IReadOnlyList<TrapFloorAvatarSetup> ResolveAvatars(GameDefinitionData definition, ModeDefinitionData activeMode)
        {
            if (definition.Avatars.Count == 0)
                throw new ArgumentException("Trap Floor requires at least one authored Avatar Definition.", nameof(definition));

            bool startingAbilities = activeMode == null || activeMode.StartingAbilityCount > 0;
            List<TrapFloorAvatarSetup> avatars = new List<TrapFloorAvatarSetup>(definition.Avatars.Count);
            for (int i = 0; i < definition.Avatars.Count; i++)
            {
                AvatarDefinitionData avatar = definition.Avatars[i];
                List<CardDefinitionData> abilities = new List<CardDefinitionData>(avatar.StartingAbilityIds.Count);
                for (int abilityIndex = 0; startingAbilities && abilityIndex < avatar.StartingAbilityIds.Count; abilityIndex++)
                {
                    string abilityId = avatar.StartingAbilityIds[abilityIndex];
                    if (!definition.TryGetCard(abilityId, out CardDefinitionData card))
                    {
                        throw new ArgumentException(
                            $"Avatar '{avatar.DisplayName}' starts with Card '{abilityId}', which is in none of the game's content sets.",
                            nameof(definition));
                    }

                    if (!string.Equals(card.Category, "Ability", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(card.Category, "Action", StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException($"Starting Card '{card.DisplayName}' is not an Ability/Action.", nameof(definition));
                    abilities.Add(card);
                }

                avatars.Add(new TrapFloorAvatarSetup(
                    new ObjectDefinitionId(ParseStableGuid(avatar.StableId, $"Avatar '{avatar.DisplayName}'")),
                    avatar.DisplayName,
                    abilities));
            }

            return avatars;
        }

        // Until the start flow lets players choose (doc 18 §15.9), seats take the Avatars in authored order.
        private static TrapFloorAvatarSetup AvatarForSeat(IReadOnlyList<TrapFloorAvatarSetup> avatars, int seatIndex)
        {
            return avatars[seatIndex % avatars.Count];
        }

        private static int MaximumStartingAbilityCount(IReadOnlyList<TrapFloorAvatarSetup> avatars, int playerCount)
        {
            int maximum = 0;
            for (int seatIndex = 0; seatIndex < playerCount; seatIndex++)
                maximum = Math.Max(maximum, AvatarForSeat(avatars, seatIndex).StartingAbilities.Count);
            return maximum;
        }

        private static IReadOnlyList<CardDefinitionData> ResolveControllerInputCards(
            GameDefinitionData gameDefinition)
        {
            if (!gameDefinition.TryGetContentSet(ControllerInputContentSetId, out GameContentSetData contentSet))
            {
                throw new ArgumentException(
                    $"Trap Floor requires authored content set '{ControllerInputContentSetId}'.",
                    nameof(gameDefinition));
            }

            List<CardDefinitionData> definitions = new List<CardDefinitionData>(contentSet.CardDefinitionIds.Count);
            HashSet<ControllerInput> representedInputs = new HashSet<ControllerInput>();
            int maximumQuantity = 0;
            for (int i = 0; i < contentSet.CardDefinitionIds.Count; i++)
            {
                if (!gameDefinition.TryGetCard(contentSet.CardDefinitionIds[i], out CardDefinitionData card))
                {
                    throw new ArgumentException(
                        "Trap Floor Controller-input content references a missing Card Definition.",
                        nameof(gameDefinition));
                }

                if (!card.RepresentedControllerInput.HasValue)
                {
                    throw new ArgumentException(
                        $"Controller Card '{card.DisplayName}' does not declare its represented input.",
                        nameof(gameDefinition));
                }

                bool vocabularyContainsInput = false;
                for (int vocabularyIndex = 0;
                     vocabularyIndex < gameDefinition.InputVocabulary.Count;
                     vocabularyIndex++)
                {
                    if (gameDefinition.InputVocabulary[vocabularyIndex] == card.RepresentedControllerInput.Value)
                    {
                        vocabularyContainsInput = true;
                        break;
                    }
                }

                if (!vocabularyContainsInput)
                {
                    throw new ArgumentException(
                        $"Controller Card '{card.DisplayName}' represents an input outside the Game vocabulary.",
                        nameof(gameDefinition));
                }

                if (!representedInputs.Add(card.RepresentedControllerInput.Value))
                {
                    throw new ArgumentException(
                        $"Trap Floor Controller-input content contains more than one definition for '{card.RepresentedControllerInput.Value}'.",
                        nameof(gameDefinition));
                }

                definitions.Add(card);
                maximumQuantity = Math.Max(maximumQuantity, card.Quantity);
            }

            for (int i = 0; i < gameDefinition.InputVocabulary.Count; i++)
            {
                if (!representedInputs.Contains(gameDefinition.InputVocabulary[i]))
                {
                    throw new ArgumentException(
                        $"Trap Floor Controller-input content is missing '{gameDefinition.InputVocabulary[i]}'.",
                        nameof(gameDefinition));
                }
            }

            List<CardDefinitionData> expanded = new List<CardDefinitionData>();
            for (int copyIndex = 0; copyIndex < maximumQuantity; copyIndex++)
            {
                for (int definitionIndex = 0; definitionIndex < definitions.Count; definitionIndex++)
                {
                    CardDefinitionData card = definitions[definitionIndex];
                    if (copyIndex < card.Quantity) expanded.Add(card);
                }
            }

            return expanded;
        }

        // Main's layout default orientation as a yaw offset from the Console (Landscape = +90, as for
        // landscape abilities). Null without a layout, which keeps the avatar at yaw 0.
        private static float? ResolveMainSlotYawOffset(ConsoleLayoutData consoleLayout)
        {
            if (consoleLayout == null) return null;
            if (!consoleLayout.TryGetSlot(MainConsoleSlotKey, out ConsoleLayoutSlotData mainSlot)
                || mainSlot.Kind != ConsoleLayoutSlotKind.Card)
                throw new ArgumentException("The Console layout has no Card slot keyed 'Main'.", nameof(consoleLayout));
            return mainSlot.DefaultOrientation == ConsoleSlotOrientation.Landscape ? 90f : 0f;
        }

        // Doc 22 §14: the layout can have more Card slots than Trap Floor's authored Main and Side slots (the mat's
        // corner slots and the back's A/B/X/Y). Every Console has every slot, so those follow the Side slots in
        // layout order. The rules do not say where on the Console a card goes (owner, 2026-10-15): every slot but
        // Main is an item slot. Without a layout there are none.
        private static IReadOnlyList<int> ResolveExtraConsoleSlotCapacities(ConsoleLayoutData consoleLayout, int sideSlotCount)
        {
            if (consoleLayout == null) return Array.Empty<int>();
            int used = 1 + sideSlotCount;
            int extraCount = consoleLayout.CardSlots.Count - used;
            if (extraCount <= 0) return Array.Empty<int>();
            int[] capacities = new int[extraCount];
            for (int i = 0; i < extraCount; i++) capacities[i] = consoleLayout.CardSlotCapacities[used + i];
            return capacities;
        }

        private static List<ContainerId> ConcatSlotIds(ContainerId[] first, ContainerId[] second)
        {
            List<ContainerId> ids = new List<ContainerId>(first.Length + second.Length);
            ids.AddRange(first);
            ids.AddRange(second);
            return ids;
        }

        private static ConsoleSlotDefinitionData ResolveConsoleSlot(
            ConsoleConfigurationData configuration,
            string role,
            int minimumCount)
        {
            for (int i = 0; i < configuration.Slots.Count; i++)
            {
                ConsoleSlotDefinitionData candidate = configuration.Slots[i];
                if (string.Equals(candidate.Role, role, StringComparison.OrdinalIgnoreCase))
                {
                    if (candidate.PhysicalSlotCount < minimumCount)
                        throw new ArgumentException($"Trap Floor Console role '{role}' has too few physical Slots.");
                    return candidate;
                }
            }

            throw new ArgumentException($"Trap Floor Console configuration is missing role '{role}'.");
        }

        private static List<GameTemplateObjectDefinition> BuildObjectDefinitions(
            GameDefinitionData definition,
            IReadOnlyList<TrapFloorAvatarSetup> avatars,
            ObjectDefinitionId pawnDefinitionId,
            ObjectDefinitionId dieDefinitionId,
            ObjectDefinitionId blindDieDefinitionId)
        {
            List<GameTemplateObjectDefinition> definitions = new List<GameTemplateObjectDefinition>
            {
                new GameTemplateObjectDefinition(pawnDefinitionId, TabletopObjectKind.Pawn, "Player Pawn"),
                new GameTemplateObjectDefinition(dieDefinitionId, TabletopObjectKind.Die, "Six-sided Die"),
                new GameTemplateObjectDefinition(blindDieDefinitionId, TabletopObjectKind.Die, "Four-sided Die"),
            };
            HashSet<ObjectDefinitionId> seen = new HashSet<ObjectDefinitionId>
            {
                pawnDefinitionId,
                dieDefinitionId,
                blindDieDefinitionId,
            };
            // Every Avatar needs its own Card definition. An authored ID that matches the Pawn, the Die or another
            // Avatar would make the Avatar card resolve to the wrong kind, so it is reported by name here.
            for (int i = 0; i < avatars.Count; i++)
            {
                if (!seen.Add(avatars[i].DefinitionId))
                {
                    throw new ArgumentException(
                        $"Avatar '{avatars[i].DisplayName}' uses stable ID '{avatars[i].DefinitionId}', which is already used by "
                        + "the Player Pawn, the Die or another Avatar. Give the Avatar a unique stable ID.",
                        nameof(definition));
                }

                definitions.Add(new GameTemplateObjectDefinition(avatars[i].DefinitionId, TabletopObjectKind.Card, avatars[i].DisplayName));
            }
            for (int i = 0; i < definition.Cards.Count; i++)
            {
                CardDefinitionData card = definition.Cards[i];
                ObjectDefinitionId id = new ObjectDefinitionId(ParseStableGuid(card.StableId, $"Card '{card.DisplayName}'"));
                if (seen.Add(id)) definitions.Add(new GameTemplateObjectDefinition(id, TabletopObjectKind.Card, card.DisplayName));
            }
            return definitions;
        }

        private static void CreateFloorBoard(
            IReadOnlyList<TrapFloorFloorContentDefinition> contentDefinitions,
            GridDefinitionData grid,
            IRandomValueSource randomValueSource,
            IDictionary<TrapFloorCoordinate, TabletopObjectId> floorCardIds,
            IDictionary<TabletopObjectId, string> labels,
            ICollection<GameTemplateObjectInstanceDefinition> objects)
        {
            List<TrapFloorFloorContentDefinition> shuffled = new List<TrapFloorFloorContentDefinition>(contentDefinitions);
            for (int i = shuffled.Count - 1; i > 0; i--)
            {
                int swapIndex = randomValueSource.NextInt(0, i + 1);
                TrapFloorFloorContentDefinition swap = shuffled[i];
                shuffled[i] = shuffled[swapIndex];
                shuffled[swapIndex] = swap;
            }

            int objectIndex = 0;
            for (int y = TrapFloorCoordinate.MinimumAxisValue; y <= grid.Rows; y++)
            {
                for (int x = TrapFloorCoordinate.MinimumAxisValue; x <= grid.Columns; x++)
                {
                    TrapFloorCoordinate coordinate = new TrapFloorCoordinate(x, y);
                    TabletopObjectId objectId = new TabletopObjectId(CreateGuid(30, ++objectIndex));
                    TrapFloorFloorContentDefinition content = shuffled[objectIndex - 1];
                    objects.Add(new GameTemplateObjectInstanceDefinition(
                        objectId,
                        content.Id,
                        TabletopObjectKind.Card,
                        CreateFloorPose(coordinate, grid, 2, objectIndex),
                        SeatId.Empty,
                        ObjectVisibility.Public,
                        true,
                        CardFace.FaceDown));
                    floorCardIds.Add(coordinate, objectId);
                    labels.Add(objectId, content.DisplayName);
                }
            }
        }

        private static void CreatePlayerSetup(
            int seatIndex,
            PlayerSeatLayoutEntry layoutSeat,
            TrapFloorCoordinate startingCorner,
            TrapFloorAvatarSetup avatar,
            ObjectDefinitionId pawnDefinitionId,
            GridDefinitionData grid,
            ConsoleSlotDefinitionData mainSlot,
            ConsoleSlotDefinitionData sideSlot,
            ContainerId controllerDeckId,
            TabletopPose? consolePoseOverride,
            ICollection<GameTemplateSeatDefinition> seats,
            ICollection<GameTemplateContainerDefinition> containers,
            ICollection<GameTemplateContainerMembership> memberships,
            ICollection<GameTemplateObjectInstanceDefinition> objects,
            IDictionary<TabletopObjectId, string> labels,
            ICollection<TrapFloorPlayerSetupDefinition> players,
            float? mainSlotYawOffset,
            TrapFloorSeatPieces seatPieces,
            IReadOnlyList<int> extraConsoleSlotCapacities)
        {
            // LAYOUT-1: the seat's Console where the saved layout puts it; its hand zone and staging row follow it.
            TabletopPose seatConsolePose = consolePoseOverride ?? GetConsolePose(layoutSeat);
            int playerNumber = seatIndex + 1;
            int idBase = seatIndex * 20;
            SeatId seatId = new SeatId(CreateGuid(40, playerNumber));
            ContainerId handId = new ContainerId(CreateGuid(41, idBase + 1));
            ContainerId mainSlotId = new ContainerId(CreateGuid(41, idBase + 2));
            ContainerId[] sideSlotIds = new ContainerId[sideSlot.PhysicalSlotCount];
            for (int i = 0; i < sideSlotIds.Length; i++)
                sideSlotIds[i] = new ContainerId(CreateGuid(41, idBase + 3 + i));

            ContainerId[] extraSlotIds = new ContainerId[extraConsoleSlotCapacities.Count];
            for (int i = 0; i < extraSlotIds.Length; i++)
                extraSlotIds[i] = new ContainerId(CreateGuid(48, (seatIndex * 32) + i + 1));

            List<ContainerId> consoleSlotIds = new List<ContainerId>(1 + sideSlotIds.Length + extraSlotIds.Length) { mainSlotId };
            consoleSlotIds.AddRange(sideSlotIds);
            consoleSlotIds.AddRange(extraSlotIds);
            seats.Add(new GameTemplateSeatDefinition(
                seatId,
                seatIndex,
                handId,
                consoleSlotIds,
                seatConsolePose));
            // The authored maximum is an assisted draw target, not a physical capacity. Zero keeps
            // the Hand technically unbounded for freeform draws beyond that recommendation.
            containers.Add(new GameTemplateContainerDefinition(
                handId,
                ContainerKind.Hand,
                seatId,
                ObjectVisibility.OwnerOnly,
                0,
                true,
                ConsoleAdjacentPlacement.ToTablePose(seatConsolePose, seatPieces.HandZone),
                (float)seatPieces.HandZone.Width,
                (float)seatPieces.HandZone.Depth));
            containers.Add(CreateContainer(
                mainSlotId,
                ContainerKind.ConsoleSlot,
                seatId,
                ObjectVisibility.Public,
                mainSlot.MaximumCardsPerSlot));
            for (int i = 0; i < sideSlotIds.Length; i++)
            {
                containers.Add(CreateContainer(
                    sideSlotIds[i],
                    ContainerKind.ConsoleSlot,
                    seatId,
                    ObjectVisibility.Public,
                    sideSlot.MaximumCardsPerSlot));
            }

            for (int i = 0; i < extraSlotIds.Length; i++)
            {
                containers.Add(CreateContainer(
                    extraSlotIds[i],
                    ContainerKind.ConsoleSlot,
                    seatId,
                    ObjectVisibility.Public,
                    extraConsoleSlotCapacities[i]));
            }

            // TABLE-1: no Controller deck or Action stack per seat. A bought Ability that does not fit in the Hand
            // is placed loose where the stack was, beside the Console.
            // P8A (owner, 2026-11-10: a starting Ability lay under the turn cartridge, which sits on this side of the
            // Console): the spot moves out past the cartridge.
            TabletopPose abilityOverflowPose =
                ConsoleAdjacentPlacement.ToTablePose(seatConsolePose, MoveOutward(seatPieces.ActionStack, ConsoleSide.Left, OverflowPastCartridge));

            // D3: a seat that has not chosen an Avatar starts with an empty Main slot and no starting Abilities.
            TabletopObjectId avatarId = avatar != null ? new TabletopObjectId(CreateGuid(42, playerNumber)) : TabletopObjectId.Empty;
            TabletopObjectId pawnId = new TabletopObjectId(CreateGuid(45, playerNumber));
            TabletopPose consolePose = seatConsolePose;
            TabletopPose avatarPose = mainSlotYawOffset.HasValue
                ? new TabletopPose(TableCoordinate.Zero, consolePose.RotationDegrees + mainSlotYawOffset.Value, 0, 0)
                : TabletopPose.Default;
            if (avatar != null)
            {
                objects.Add(CreatePlayerCard(avatarId, avatar.DefinitionId, seatId, avatarPose));
                labels.Add(avatarId, $"P{playerNumber}\n{avatar.DisplayName}");
            }
            objects.Add(new GameTemplateObjectInstanceDefinition(
                pawnId,
                pawnDefinitionId,
                TabletopObjectKind.Pawn,
                CreateWaitingPose(startingCorner, grid, 6, playerNumber),
                seatId,
                ObjectVisibility.Public,
                false,
                CardFace.FaceUp));

            memberships.Add(new GameTemplateContainerMembership(
                mainSlotId,
                avatar != null ? new[] { avatarId } : Array.Empty<TabletopObjectId>()));
            for (int i = 0; i < sideSlotIds.Length; i++)
            {
                memberships.Add(new GameTemplateContainerMembership(sideSlotIds[i], Array.Empty<TabletopObjectId>()));
            }

            for (int i = 0; i < extraSlotIds.Length; i++)
            {
                memberships.Add(new GameTemplateContainerMembership(extraSlotIds[i], Array.Empty<TabletopObjectId>()));
            }

            int startingCount = avatar != null ? avatar.StartingAbilities.Count : 0;
            for (int i = 0; i < startingCount; i++)
            {
                CardDefinitionData ability = avatar.StartingAbilities[i];
                TabletopObjectId abilityId = new TabletopObjectId(CreateGuid(46, (seatIndex * 100) + i + 1));
                ObjectDefinitionId abilityDefinitionId = new ObjectDefinitionId(
                    ParseStableGuid(ability.StableId, $"Ability '{ability.DisplayName}'"));
                TabletopPose stagingPose = CreateStartingAbilityStagingPose(
                    consolePose,
                    seatPieces.Staging[i],
                    i,
                    ability.Orientation,
                    seatPieces.StagingTurnDegrees);
                objects.Add(CreatePlayerCard(abilityId, abilityDefinitionId, seatId, stagingPose));
                labels.Add(abilityId, ability.DisplayName);
            }

            memberships.Add(new GameTemplateContainerMembership(handId, Array.Empty<TabletopObjectId>()));
            players.Add(new TrapFloorPlayerSetupDefinition(
                seatIndex,
                seatId,
                handId,
                mainSlotId,
                ConcatSlotIds(sideSlotIds, extraSlotIds),
                controllerDeckId,
                ContainerId.Empty,
                avatarId,
                pawnId,
                startingCorner,
                abilityOverflowPose));
        }

        private static GameTemplateObjectInstanceDefinition CreatePlayerCard(
            TabletopObjectId id,
            ObjectDefinitionId definitionId,
            SeatId ownerSeatId,
            TabletopPose pose)
        {
            return new GameTemplateObjectInstanceDefinition(
                id,
                definitionId,
                TabletopObjectKind.Card,
                pose,
                ownerSeatId,
                ObjectVisibility.Public,
                false,
                CardFace.FaceUp);
        }

        private static TabletopPose CreateStartingAbilityStagingPose(
            TabletopPose consolePose,
            ConsoleLocalRect stagingRect,
            int abilityIndex,
            CardOrientation orientation,
            float turnDegrees)
        {
            TabletopPose centre = ConsoleAdjacentPlacement.ToTablePose(consolePose, stagingRect);
            float orientationOffset = orientation == CardOrientation.Landscape ? 90f : 0f;
            return new TabletopPose(
                centre.Position,
                consolePose.RotationDegrees + orientationOffset + turnDegrees,
                consolePose.Layer,
                abilityIndex);
        }

        // The pieces beside every Console, in console-local space; the same for every seat. SEAT-1: the hand zone,
        // the action stack and the starting Abilities follow the seat pieces layout (z toward the board, x outward).
        private static TrapFloorSeatPieces CreateSeatPieces(
            ConsoleAdjacentPlacement placement,
            int stagingCount,
            TrapFloorSeatPiecesLayout layout)
        {
            // Piles sit in bays (bay footprint); the hand zone and staged cards use the card footprint.
            ConsoleLocalRect controllerDeck = placement.PlaceBeside(ConsoleSide.Right, ControllerDeckAlongZ, null, true);
            ConsoleLocalRect handZone = MoveOutward(
                placement.PlaceBeside(ConsoleSide.Right, layout.HandZoneTowardBoard, controllerDeck),
                ConsoleSide.Right,
                layout.HandZoneOutward);
            ConsoleLocalRect actionStack = MoveOutward(
                placement.PlaceBeside(ConsoleSide.Left, layout.ActionStackTowardBoard, null, true),
                ConsoleSide.Left,
                layout.ActionStackOutward);
            // A row going outward past the pile on its side, each card the layout's gap from the one before.
            ConsoleSide side = layout.StartingAbilitiesSide;
            ConsoleLocalRect innerPiece = side == ConsoleSide.Left ? actionStack : handZone;
            List<ConsoleLocalRect> staging = new List<ConsoleLocalRect>(stagingCount);
            for (int i = 0; i < stagingCount; i++)
            {
                staging.Add(i == 0
                    ? MoveOutward(
                        placement.PlaceBeside(side, layout.StartingAbilitiesTowardBoard, innerPiece),
                        side,
                        layout.StartingAbilitiesOutward)
                    : MoveOutward(staging[i - 1], side, staging[i - 1].Width + layout.StartingAbilitiesGap));
            }

            return new TrapFloorSeatPieces(
                controllerDeck,
                handZone,
                actionStack,
                staging,
                layout.StartingAbilitiesTurnDegrees);
        }

        private const double OverflowPastCartridge = 1.3d; // table units (about a card width each)

        private static ConsoleLocalRect MoveOutward(ConsoleLocalRect rect, ConsoleSide side, double outward)
        {
            return outward == 0d
                ? rect
                : new ConsoleLocalRect(rect.CenterX + ((int)side * outward), rect.CenterZ, rect.Width, rect.Depth);
        }

        // Build-time check: every seat's Console shape and pieces, the board and the table surface.
        private static void CheckSeatPlacement(
            ConsoleAdjacentPlacement placement,
            TrapFloorSeatPieces pieces,
            PlayerLayoutDefinition playerLayout,
            TabletopBounds boardBounds,
            TrapFloorTableSetup tableSetup)
        {
            List<ConsoleAdjacentPlacementItem> items = new List<ConsoleAdjacentPlacementItem>
            {
                new ConsoleAdjacentPlacementItem("board", -1, boardBounds, false),
            };
            for (int seatIndex = 0; seatIndex < playerLayout.OccupiedSeatCount; seatIndex++)
            {
                playerLayout.TryGetSeat(seatIndex, out PlayerSeatLayoutEntry layoutSeat);
                TabletopPose consolePose = ConsolePoseFor(layoutSeat, tableSetup);
                for (int i = 0; i < placement.ConsoleShape.Count; i++)
                {
                    items.Add(new ConsoleAdjacentPlacementItem(
                        "console",
                        seatIndex,
                        ConsoleAdjacentPlacement.ToTableBounds(consolePose, placement.ConsoleShape[i]),
                        false));
                }

                AddPiece(items, "controller deck", seatIndex, consolePose, pieces.ControllerDeck);
                AddPiece(items, "hand zone", seatIndex, consolePose, pieces.HandZone);
                AddPiece(items, "action stack", seatIndex, consolePose, pieces.ActionStack);
                for (int i = 0; i < pieces.Staging.Count; i++)
                {
                    AddPiece(items, $"staging {i + 1}", seatIndex, consolePose, pieces.Staging[i]);
                }
            }

            // T-2: no fixed table edge here; the table grows to hold every seat when the game starts.
            ConsoleAdjacentPlacementReport report = ConsoleAdjacentPlacement.Check(
                items,
                null,
                placement.Settings);
            if (!report.Passes)
            {
                throw new InvalidOperationException($"Trap Floor seat placement check failed: {report.Describe()}.");
            }
        }

        private static void AddPiece(
            List<ConsoleAdjacentPlacementItem> items,
            string label,
            int seatIndex,
            TabletopPose consolePose,
            ConsoleLocalRect rect)
        {
            items.Add(new ConsoleAdjacentPlacementItem(
                label,
                seatIndex,
                ConsoleAdjacentPlacement.ToTableBounds(consolePose, rect),
                true));
        }

        private sealed class TrapFloorSeatPieces
        {
            public TrapFloorSeatPieces(
                ConsoleLocalRect controllerDeck,
                ConsoleLocalRect handZone,
                ConsoleLocalRect actionStack,
                IReadOnlyList<ConsoleLocalRect> staging,
                float stagingTurnDegrees)
            {
                ControllerDeck = controllerDeck;
                HandZone = handZone;
                ActionStack = actionStack;
                Staging = staging;
                StagingTurnDegrees = stagingTurnDegrees;
            }

            public ConsoleLocalRect ControllerDeck { get; }
            public ConsoleLocalRect HandZone { get; }
            public ConsoleLocalRect ActionStack { get; }
            public IReadOnlyList<ConsoleLocalRect> Staging { get; }
            public float StagingTurnDegrees { get; }
        }

        private sealed class TrapFloorAvatarSetup
        {
            public TrapFloorAvatarSetup(
                ObjectDefinitionId definitionId,
                string displayName,
                IReadOnlyList<CardDefinitionData> startingAbilities)
            {
                DefinitionId = definitionId;
                DisplayName = displayName;
                StartingAbilities = startingAbilities;
            }

            public ObjectDefinitionId DefinitionId { get; }
            public string DisplayName { get; }
            public IReadOnlyList<CardDefinitionData> StartingAbilities { get; }
        }

        private static GameTemplateObjectInstanceDefinition CreateFloorfallDie(
            TabletopObjectId objectId,
            ObjectDefinitionId definitionId,
            double tableX,
            double tableY,
            int sideCount = TrapFloorFloorfallService.DieSideCount)
        {
            return new GameTemplateObjectInstanceDefinition(
                objectId,
                definitionId,
                TabletopObjectKind.Die,
                new TabletopPose(new TableCoordinate(tableX, tableY), 0f, 0, 0),
                SeatId.Empty,
                ObjectVisibility.Public,
                false,
                CardFace.FaceUp,
                sideCount,
                1);
        }

        // Each pawn starts on a corner on its own side of the board: of the two corners on the seat's side, the one
        // to the player's left as they face the board. Worked out from where each seat sits, so any layout works;
        // a seat never takes a corner another seat already has (more seats than corners then share).
        private static TrapFloorCoordinate[] AssignStartingCorners(
            PlayerLayoutDefinition playerLayout,
            GridDefinitionData grid,
            int seatCount)
        {
            TrapFloorCoordinate[] corners =
            {
                new TrapFloorCoordinate(1, 1),
                new TrapFloorCoordinate(grid.Columns, 1),
                new TrapFloorCoordinate(grid.Columns, grid.Rows),
                new TrapFloorCoordinate(1, grid.Rows),
            };
            double[] cornerX = { -1d, 1d, 1d, -1d };
            double[] cornerY = { -1d, -1d, 1d, 1d };
            bool[] taken = new bool[corners.Length];
            TrapFloorCoordinate[] result = new TrapFloorCoordinate[seatCount];
            for (int seat = 0; seat < seatCount; seat++)
            {
                double outX = 0d;
                double outY = -1d;
                if (playerLayout.TryGetSeat(seat, out PlayerSeatLayoutEntry entry))
                {
                    double dx = entry.PlayerZonePose.Position.X - grid.OriginX;
                    double dy = entry.PlayerZonePose.Position.Y - grid.OriginY;
                    double length = Math.Sqrt((dx * dx) + (dy * dy));
                    if (length > 1e-6d)
                    {
                        outX = dx / length;
                        outY = dy / length;
                    }
                }

                // The player's left as they face the board centre.
                double leftX = outY;
                double leftY = -outX;
                int best = -1;
                double bestScore = double.NegativeInfinity;
                for (int c = 0; c < corners.Length; c++)
                {
                    if (taken[c]) continue;
                    double score = (cornerX[c] * outX) + (cornerY[c] * outY)
                        + (0.5d * ((cornerX[c] * leftX) + (cornerY[c] * leftY)));
                    if (score > bestScore)
                    {
                        bestScore = score;
                        best = c;
                    }
                }

                if (best < 0)
                {
                    best = seat % corners.Length;
                }
                else
                {
                    taken[best] = true;
                }

                result[seat] = corners[best];
            }

            return result;
        }

        private static TabletopPose CreateFloorPose(
            TrapFloorCoordinate coordinate,
            GridDefinitionData grid,
            int layer,
            int localOrder)
        {
            if (coordinate.X > grid.Columns || coordinate.Y > grid.Rows)
                throw new ArgumentOutOfRangeException(nameof(coordinate), "Floor coordinate is outside the authored Grid.");
            return new TabletopPose(
                new TableCoordinate(
                    grid.OriginX + ((coordinate.X - ((grid.Columns + 1d) * 0.5d)) * grid.ColumnPitch),
                    grid.OriginY + ((coordinate.Y - ((grid.Rows + 1d) * 0.5d)) * grid.RowPitch)),
                0f,
                layer,
                localOrder);
        }

        // Owner, 2026-11-14 ("I want all the pawns to start from this position rather than on the first tile"): a pawn
        // starts beside the board, one cell outside its starting corner along the corner's row; its first step is onto
        // that corner (1 step), so the corner tile is free to use. Safe there until it enters.
        private static TabletopPose CreateWaitingPose(TrapFloorCoordinate corner, GridDefinitionData grid, int layer, int localOrder)
        {
            double outward = corner.X <= 1 ? -1d : 1d;
            return new TabletopPose(
                new TableCoordinate(
                    grid.OriginX + ((corner.X + outward - ((grid.Columns + 1d) * 0.5d)) * grid.ColumnPitch),
                    grid.OriginY + ((corner.Y - ((grid.Rows + 1d) * 0.5d)) * grid.RowPitch)),
                0f,
                layer,
                localOrder);
        }

        private static TabletopBounds CreateBoardBounds(GridDefinitionData grid)
        {
            double halfWidth = (((grid.Columns - 1) * grid.ColumnPitch) + grid.CellWidth) * 0.5d;
            double halfHeight = (((grid.Rows - 1) * grid.RowPitch) + grid.CellHeight) * 0.5d;
            return new TabletopBounds(
                new TableCoordinate(grid.OriginX - halfWidth, grid.OriginY - halfHeight),
                new TableCoordinate(grid.OriginX + halfWidth, grid.OriginY + halfHeight));
        }

        private static float ScaleCameraSize(GridDefinitionData grid)
        {
            double width = ((grid.Columns - 1) * grid.ColumnPitch) + grid.CellWidth;
            double height = ((grid.Rows - 1) * grid.RowPitch) + grid.CellHeight;
            double scale = Math.Max(width / 4.32d, height / 6d);
            return (float)(DefaultCameraOrthographicSize * scale);
        }

        public static TabletopPose GetConsolePose(PlayerSeatLayoutEntry layoutSeat)
        {
            if (layoutSeat == null) throw new ArgumentNullException(nameof(layoutSeat));
            // T-1: each Console stands outside the playmat (the circle grows only along the seat's direction).
            TabletopPose anchor = layoutSeat.ConsoleAnchorPose;
            return ProjectToRadius(anchor, Math.Max(PlayerConsoleRadius, PlayMatEdgeDistance(anchor.Position) + ConsoleOutsidePlayMat));
        }

        /// <summary>
        /// SETUP-1: where a seat's Console goes by default: its place in the table setup (found by the 4-player
        /// layout seat it comes from, so 2 or 3 players keep their sides), else the built-in place.
        /// </summary>
        public static TabletopPose ConsolePoseFor(PlayerSeatLayoutEntry layoutSeat, TrapFloorTableSetup tableSetup)
        {
            if (tableSetup != null
                && layoutSeat != null
                && tableSetup.TryGetConsole(StandardSeatIndexOf(layoutSeat), out TabletopPose pose))
            {
                return pose;
            }

            return GetConsolePose(layoutSeat);
        }

        // The 4-player layout seat a (possibly fewer-player) layout seat was made from; -1 when none matches.
        private static int StandardSeatIndexOf(PlayerSeatLayoutEntry layoutSeat)
        {
            PlayerLayoutDefinition standard = PlayerLayoutPresets.StandardFourPlayer;
            TableCoordinate anchor = layoutSeat.ConsoleAnchorPose.Position;
            for (int i = 0; i < standard.OccupiedSeatCount; i++)
            {
                if (!standard.TryGetSeat(i, out PlayerSeatLayoutEntry seat)) continue;
                TableCoordinate candidate = seat.ConsoleAnchorPose.Position;
                if (Math.Abs(candidate.X - anchor.X) < 1e-6d && Math.Abs(candidate.Y - anchor.Y) < 1e-6d) return i;
            }

            return -1;
        }

        private static TabletopPose? SetupPlace(TrapFloorTableSetup tableSetup, Func<TrapFloorTableSetup, TabletopPose> place)
        {
            return tableSetup != null ? place(tableSetup) : (TabletopPose?)null;
        }

        /// <summary>
        /// T-2 (owner, 2026-10-23: "resize the table to a default point where the maximum number of players can be
        /// seated"): half the table's width and depth (around the board's centre) that the playmat and every seat of
        /// the 4-player layout need, with a margin.
        /// </summary>
        public static void TableHalfSizeForMostPlayers(out double halfWidth, out double halfDepth)
        {
            TableHalfSizeForMostPlayers(null, out halfWidth, out halfDepth);
        }

        /// <summary>SETUP-1: as above, for the game's table setup (null: the built-in places).</summary>
        public static void TableHalfSizeForMostPlayers(
            TrapFloorTableSetup tableSetup,
            out double halfWidth,
            out double halfDepth)
        {
            halfWidth = (tableSetup != null ? tableSetup.BoardMatWidth : PlayMatWidth) * 0.5d;
            halfDepth = (tableSetup != null ? tableSetup.BoardMatDepth : PlayMatDepth) * 0.5d;
            PlayerLayoutDefinition layout = PlayerLayoutPresets.StandardFourPlayer;
            for (int i = 0; i < layout.OccupiedSeatCount; i++)
            {
                if (!layout.TryGetSeat(i, out PlayerSeatLayoutEntry seat)) continue;
                TabletopPose pose = ConsolePoseFor(seat, tableSetup);
                double radians = pose.RotationDegrees * (Math.PI / 180d);
                double cos = Math.Abs(Math.Cos(radians));
                double sin = Math.Abs(Math.Sin(radians));
                halfWidth = Math.Max(halfWidth, Math.Abs(pose.Position.X) + (cos * SeatReachAcross) + (sin * SeatReachDeep));
                halfDepth = Math.Max(halfDepth, Math.Abs(pose.Position.Y) + (sin * SeatReachAcross) + (cos * SeatReachDeep));
            }

            halfWidth += TableEdgeMargin;
            halfDepth += TableEdgeMargin;
        }

        // From the board's centre to the playmat's edge, in the direction of the point.
        private static double PlayMatEdgeDistance(TableCoordinate point)
        {
            double length = Math.Sqrt((point.X * point.X) + (point.Y * point.Y));
            if (length <= 0d) return 0d;
            double dx = Math.Abs(point.X) / length;
            double dy = Math.Abs(point.Y) / length;
            double toSide = dx > 1e-9d ? (PlayMatWidth * 0.5d) / dx : double.PositiveInfinity;
            double toEnd = dy > 1e-9d ? (PlayMatDepth * 0.5d) / dy : double.PositiveInfinity;
            return Math.Min(toSide, toEnd);
        }

        private static TabletopPose ProjectToRadius(TabletopPose pose, double radius)
        {
            double sourceRadius = Math.Sqrt((pose.Position.X * pose.Position.X) + (pose.Position.Y * pose.Position.Y));
            if (sourceRadius <= 0d)
                throw new ArgumentException("Trap Floor player-area anchors must be offset from the Board center.", nameof(pose));
            double scale = radius / sourceRadius;
            return new TabletopPose(
                new TableCoordinate(pose.Position.X * scale, pose.Position.Y * scale),
                pose.RotationDegrees,
                pose.Layer,
                pose.LocalOrder);
        }

        private static GameTemplateContainerDefinition CreateContainer(
            ContainerId id,
            ContainerKind kind,
            SeatId ownerSeatId,
            ObjectVisibility visibility,
            int capacity)
        {
            return new GameTemplateContainerDefinition(
                id,
                kind,
                ownerSeatId,
                visibility,
                capacity,
                false,
                TabletopPose.Default);
        }

        private static Guid ParseStableGuid(string stableId, string label)
        {
            if (!Guid.TryParse(stableId, out Guid id))
                throw new ArgumentException($"{label} stable ID '{stableId}' must be a GUID.");
            return id;
        }

        private static Guid CreateGuid(int category, int index)
        {
            return new Guid(
                unchecked((int)0x54460000) + category,
                unchecked((short)0x4f4f),
                unchecked((short)0x4000),
                0x80,
                0x00,
                (byte)(category >> 8),
                (byte)category,
                (byte)(index >> 24),
                (byte)(index >> 16),
                (byte)(index >> 8),
                (byte)index);
        }

        private static int StableStringHash(string value)
        {
            unchecked
            {
                uint hash = 2166136261u;
                for (int i = 0; i < value.Length; i++)
                {
                    hash ^= value[i];
                    hash *= 16777619u;
                }

                return (int)hash;
            }
        }
    }
}
