using System;
using System.Collections.Generic;
using System.Text;
using KahaGameCore.Effects;

namespace KahaGameCore.GameEvents.Editor
{
    [Serializable]
    internal sealed class GameEventCommandDraft
    {
        public string Name;
        public List<string> Arguments = new List<string>();
    }

    /// <summary>A validation error that belongs to one command row.</summary>
    internal sealed class GameEventCommandException : InvalidOperationException
    {
        public GameEventCommandException(int commandIndex, string message)
            : base(message)
        {
            CommandIndex = commandIndex;
        }

        /// <summary>Zero-based row in the command list.</summary>
        public int CommandIndex { get; }
    }

    internal static class GameEventCommandDraftOperations
    {
        public static void InsertBlank(
            List<GameEventCommandDraft> drafts,
            int index)
        {
            if (drafts == null) throw new ArgumentNullException(nameof(drafts));
            if (index < 0 || index > drafts.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            drafts.Insert(index, new GameEventCommandDraft());
        }

        /// <summary>
        /// Moves one row so it lands before the row that was at
        /// <paramref name="insertBefore"/> (Count moves it to the end).
        /// Only that row moves; If, Else and End If can each be dragged on
        /// their own to change which rows a block encloses.
        /// Returns false when the row would stay where it is.
        /// </summary>
        public static bool Move(
            List<GameEventCommandDraft> drafts,
            int fromIndex,
            int insertBefore)
        {
            if (drafts == null) throw new ArgumentNullException(nameof(drafts));
            if (fromIndex < 0 || fromIndex >= drafts.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(fromIndex));
            }

            if (insertBefore < 0 || insertBefore > drafts.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(insertBefore));
            }

            if (insertBefore == fromIndex || insertBefore == fromIndex + 1)
            {
                return false;
            }

            GameEventCommandDraft moving = drafts[fromIndex];
            drafts.RemoveAt(fromIndex);
            drafts.Insert(insertBefore > fromIndex ? insertBefore - 1 : insertBefore, moving);
            return true;
        }

        /// <summary>
        /// Removes one row. Removing an If also removes its Else and End If,
        /// so the rows it enclosed stay and move out one level.
        /// </summary>
        public static void Remove(
            List<GameEventCommandDraft> drafts,
            int index)
        {
            if (drafts == null) throw new ArgumentNullException(nameof(drafts));
            if (index < 0 || index >= drafts.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            List<int> removed = new List<int> { index };
            if (drafts[index]?.Name == GameEventControlFlow.IfCommandName)
            {
                GameEventCommandStructure structure = GameEventControlFlow.Analyze(
                    drafts.ConvertAll(draft => draft?.Name ?? string.Empty));
                int target = structure.GetJumpTarget(index);
                if (target >= 0 && drafts[target].Name == GameEventControlFlow.ElseCommandName)
                {
                    removed.Add(target);
                    target = structure.GetJumpTarget(target);
                }

                if (target >= 0)
                {
                    removed.Add(target);
                }
            }

            removed.Sort();
            for (int position = removed.Count - 1; position >= 0; position--)
            {
                drafts.RemoveAt(removed[position]);
            }
        }

        public static void Duplicate(
            List<GameEventCommandDraft> drafts,
            int sourceIndex)
        {
            if (drafts == null) throw new ArgumentNullException(nameof(drafts));
            if (sourceIndex < 0 || sourceIndex >= drafts.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(sourceIndex));
            }

            GameEventCommandDraft source = drafts[sourceIndex] ??
                throw new InvalidOperationException(
                    $"Command row {sourceIndex + 1} is missing.");
            drafts.Insert(
                sourceIndex + 1,
                new GameEventCommandDraft
                {
                    Name = source.Name,
                    Arguments = new List<string>(source.Arguments)
                });
        }
    }

    internal static class GameEventCommandDraftCodec
    {
        public static List<GameEventCommandDraft> Parse(string source)
        {
            EffectParseResult result = new EffectRuntime(new EffectCommandRegistry()).Parse(source);
            if (!result.IsSuccess)
            {
                throw new InvalidOperationException(result.FormatDiagnostics());
            }

            if (result.Program.UsesExplicitTimings)
            {
                throw new InvalidOperationException(
                    "Game Event Commands must be a flat command sequence; TriggerTiming belongs to the document field.");
            }

            List<GameEventCommandDraft> drafts = new List<GameEventCommandDraft>();
            foreach (EffectCommandCall call in result.Program.Blocks[0].Commands)
            {
                drafts.Add(new GameEventCommandDraft
                {
                    Name = call.Name,
                    Arguments = new List<string>(call.Arguments)
                });
            }

            return drafts;
        }

        public static string Serialize(IReadOnlyList<GameEventCommandDraft> drafts)
        {
            if (drafts == null) throw new ArgumentNullException(nameof(drafts));

            StringBuilder builder = new StringBuilder();
            for (int index = 0; index < drafts.Count; index++)
            {
                GameEventCommandDraft draft = drafts[index] ??
                    throw new InvalidOperationException($"Command row {index + 1} is missing.");
                if (string.IsNullOrWhiteSpace(draft.Name))
                {
                    throw new InvalidOperationException($"Command row {index + 1} has no command selected.");
                }

                builder.Append(draft.Name).Append('(');
                for (int argumentIndex = 0;
                     argumentIndex < draft.Arguments.Count;
                     argumentIndex++)
                {
                    if (argumentIndex > 0)
                    {
                        builder.Append(',');
                    }

                    AppendArgument(builder, draft.Arguments[argumentIndex] ?? string.Empty);
                }

                builder.Append(");");
            }

            return builder.ToString();
        }

        private static void AppendArgument(StringBuilder builder, string argument)
        {
            if (!NeedsQuoting(argument))
            {
                builder.Append(argument);
                return;
            }

            builder.Append('"');
            for (int index = 0; index < argument.Length; index++)
            {
                switch (argument[index])
                {
                    case '\\': builder.Append("\\\\"); break;
                    case '"': builder.Append("\\\""); break;
                    case '\n': builder.Append("\\n"); break;
                    case '\r': builder.Append("\\r"); break;
                    case '\t': builder.Append("\\t"); break;
                    default: builder.Append(argument[index]); break;
                }
            }

            builder.Append('"');
        }

        private static bool NeedsQuoting(string argument)
        {
            if (argument.Length == 0 ||
                !string.Equals(argument, argument.Trim(), StringComparison.Ordinal))
            {
                return true;
            }

            int depth = 0;
            for (int index = 0; index < argument.Length; index++)
            {
                char current = argument[index];
                if (current == '(') depth++;
                else if (current == ')') depth--;
                else if ((current == ',' || current == ';') && depth == 0) return true;
                else if (current == '{' || current == '}') return true;
                else if (current == '"' || current == '\\' || current == '\n' ||
                         current == '\r' || current == '\t') return true;
            }

            return false;
        }
    }
}
