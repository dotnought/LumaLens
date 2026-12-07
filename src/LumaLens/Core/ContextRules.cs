using System;
using System.Collections.Generic;

namespace LumaLens.Core
{
    internal enum ContextKind
    {
        Unknown,
        Gameplay,
        OptionalActivity,
        Overlay,
        Scripted
    }

    internal static class ContextRules
    {
        private static readonly HashSet<string> Ordinary = Names(
            "Default, DefaultMode, None, Normal, NormalMode, Free, FreeRoam, Game, Gameplay, GamePlayMode, " +
            "Player, PlayerControl, PlayerMovement, CharacterControl, InGame, Playing, Exploration, Exploring, " +
            "World, WorldGameplay, Movement, Walking, Farm, Farming, DefaultGameplay");
        private static readonly HashSet<string> Optional = Names(
            "Fishing, Fish, Building, Build, Placement, Placing, BuildingPlacement, BuildPlacement, " +
            "Blueprint, Blueprints, BlueprintPlacement, PlacingBlueprint, Decorating");
        private static readonly HashSet<string> Overlay = Names(
            "Inventory, Menu, Pause, Paused, PauseMenu, Console, TextEntry, Chat, Quest, QuestLog, " +
            "Minimap, Map, Journal, Gestures, Gesture, Ui, Dialog, Dialogue, Settings, Options, Shop, Crafting, " +
            "Throwing, Spraying");
        private static readonly HashSet<string> Scripted = Names(
            "Cutscene, Cutscenes, Cinematic, Loading, LoadingScreen, Credits, Title, MainMenu, Transition, " +
            "Spectator, Spectating, Minigame, MiniGame, Disabled, Inactive, Scripted, TutorialCutscene");
        private static readonly HashSet<string> Tracking = Names(
            "Default, Normal, Standard, Tracking, Track, Follow, Following, Player, FollowPlayer, TrackingPlayer, " +
            "Target, FollowTarget, TrackingTarget, TopDown, TopDownTracking, ThirdPerson, Orbit, FreeLook, " +
            "Gameplay, Game, None, DefaultMode, NormalMode, ThirdPersonOrbit, PlayerTracking, TrackTarget, " +
            "TrackPlayer, PlayerFollow, DefaultTracking, FollowMode, TrackingMode");

        // Config values are normalized once. Enum flags are combined in order of most restrictive.
        internal static HashSet<string> Names(string csv)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var part in (csv ?? "").Split(new[] { ',', '|' }, StringSplitOptions.RemoveEmptyEntries))
            {
                var name = part.Trim();
                if (name.Length > 0)
                    names.Add(name);
            }

            return names;
        }

        internal static ContextKind Single(string mode, HashSet<string> extra)
        {
            if (Scripted.Contains(mode))
                return ContextKind.Scripted;
            if (Overlay.Contains(mode))
                return ContextKind.Overlay;
            if (Optional.Contains(mode))
                return ContextKind.OptionalActivity;
            return Ordinary.Contains(mode) || extra.Contains(mode) ? ContextKind.Gameplay : ContextKind.Unknown;
        }

        internal static ContextKind Combine(ContextKind first, ContextKind second)
        {
            if (first == ContextKind.Scripted || second == ContextKind.Scripted)
                return ContextKind.Scripted;
            if (first == ContextKind.Overlay || second == ContextKind.Overlay)
                return ContextKind.Overlay;
            if (first == ContextKind.Unknown || second == ContextKind.Unknown)
                return ContextKind.Unknown;
            return first == ContextKind.OptionalActivity || second == ContextKind.OptionalActivity
                ? ContextKind.OptionalActivity : ContextKind.Gameplay;
        }

        internal static bool TrackingMode(string mode, HashSet<string> extra) =>
            !Scripted.Contains(mode) && !Overlay.Contains(mode) && (Tracking.Contains(mode) || extra.Contains(mode));

        internal static bool ProjectionAllowed(ContextKind context, bool tracking, bool ownsTarget) =>
            tracking && ownsTarget && (context == ContextKind.Gameplay ||
                context == ContextKind.OptionalActivity || context == ContextKind.Overlay);

        internal static bool InputAllowed(ContextKind context, bool focused, bool uiOpen, bool allowOptional) =>
            focused && !uiOpen && (context == ContextKind.Gameplay ||
                (context == ContextKind.OptionalActivity && allowOptional));
    }
}
