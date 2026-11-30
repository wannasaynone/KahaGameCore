using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Cysharp.Threading.Tasks;
using KahaGameCore.Effects;
using KahaGameCore.GameFlowSystem.DefaultImplements;
using KahaGameCore.Parameters;
using KahaGameCore.Parameters.EffectsIntegration;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace KahaGameCore.GameEvents.Tests
{
    public sealed class GameEventRunnerTests
    {
        private sealed class RecordingCommand : IEffectCommand
        {
            private readonly List<string> records;

            public RecordingCommand(List<string> records)
            {
                this.records = records;
            }

            public UniTask ExecuteAsync(
                EffectExecutionContext context,
                IReadOnlyList<string> arguments,
                CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                records.Add(arguments[0]);
                return UniTask.CompletedTask;
            }
        }

        private sealed class BlockingCommand : IEffectCommand
        {
            private readonly List<string> records;
            private readonly UniTaskCompletionSource release = new UniTaskCompletionSource();

            public BlockingCommand(List<string> records)
            {
                this.records = records;
            }

            public async UniTask ExecuteAsync(
                EffectExecutionContext context,
                IReadOnlyList<string> arguments,
                CancellationToken cancellationToken)
            {
                records.Add(arguments[0] + "-start");
                await release.Task.AttachExternalCancellation(cancellationToken);
                records.Add(arguments[0] + "-end");
            }

            public void Release()
            {
                release.TrySetResult();
            }
        }

        [Test]
        public void RunAsync_DirectFileExecutesSetParameter()
        {
            ParameterStore parameters = new ParameterStore(new[]
            {
                ParameterDefinition.Int("machine_01_stage", "Machine Stage", 0, 0, 2)
            });
            GameFlowExpressions expressions = new GameFlowExpressions(parameters);
            EffectCommandRegistry registry = new EffectCommandRegistry();
            registry.Register(new EffectCommandDefinition(
                name: "SetParameter",
                displayName: "Set Parameter",
                category: "Parameters",
                new[]
                {
                    new EffectCommandParameterDefinition("key", EffectCommandParameterKind.ParameterKey),
                    new EffectCommandParameterDefinition("value", EffectCommandParameterKind.Literal)
                },
                new SetParameterCommand(parameters)));
            EffectRuntime effects = new EffectRuntime(registry);
            GameEventDocumentJsonCodec codec = new GameEventDocumentJsonCodec();
            GameEventCatalog catalog = new GameEventCatalog(Array.Empty<TextAsset>(), codec);
            GameEventRunner runner = new GameEventRunner(catalog, effects, parameters);
            TextAsset file = new TextAsset(@"{
  ""SchemaVersion"": 2,
  ""DocumentGuid"": ""4c920099-f4f8-4ed6-b7f4-7acf7e105be8"",
  ""DisplayName"": ""Activate Machine"",
  ""TriggerTiming"": ""machine_interact"",
  ""Condition"": ""$machine_01_stage == 0"",
  ""Commands"": ""SetParameter(machine_01_stage,1);""
}") { name = "MachineActivate.gameevent.json" };

            try
            {
                runner.RunAsync(file, new EventContext(CancellationToken.None))
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(file);
            }

            Assert.That(parameters.GetInt("machine_01_stage"), Is.EqualTo(1));
        }

        [Test]
        public void TriggerAsync_UsesCatalogOrderAndCandidateSnapshot()
        {
            ParameterStore parameters = new ParameterStore(new[]
            {
                ParameterDefinition.Int("Gate", "Gate", 0, 0, 1)
            });
            GameFlowExpressions expressions = new GameFlowExpressions(parameters);
            List<string> records = new List<string>();
            EffectCommandRegistry registry = new EffectCommandRegistry();
            RegisterSetParameter(registry, parameters, expressions);
            registry.Register(new EffectCommandDefinition(
                name: "Record",
                displayName: "Record",
                category: "Tests",
                new[]
                {
                    new EffectCommandParameterDefinition("value", EffectCommandParameterKind.Literal)
                },
                new RecordingCommand(records)));

            TextAsset firstHigh = CreateEvent(
                "10000000-0000-0000-0000-000000000001",
                "First High",
                "tick",
                "$Gate == 0",
                "Record(high-first);SetParameter(Gate,1);");
            TextAsset secondHigh = CreateEvent(
                "10000000-0000-0000-0000-000000000002",
                "Second High",
                "tick",
                "$Gate == 0",
                "Record(high-second);");
            TextAsset lower = CreateEvent(
                "10000000-0000-0000-0000-000000000003",
                "Lower",
                "tick",
                "",
                "Record(low);");
            TextAsset lateMatch = CreateEvent(
                "10000000-0000-0000-0000-000000000004",
                "Late Match",
                "tick",
                "$Gate == 1",
                "Record(late-match);");
            TextAsset[] files = { firstHigh, secondHigh, lower, lateMatch };

            try
            {
                GameEventDocumentJsonCodec codec = new GameEventDocumentJsonCodec();
                GameEventCatalog catalog = new GameEventCatalog(files, codec);
                GameEventRunner runner = new GameEventRunner(
                    catalog,
                    new EffectRuntime(registry),
                    parameters,
                    codec);

                runner.TriggerAsync("tick", new EventContext(CancellationToken.None))
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                for (int index = 0; index < files.Length; index++)
                {
                    UnityEngine.Object.DestroyImmediate(files[index]);
                }
            }

            CollectionAssert.AreEqual(new[] { "high-first", "high-second", "low" }, records);
            Assert.That(parameters.GetInt("Gate"), Is.EqualTo(1));
        }

        [Test]
        public async Task RunAndTriggerAsync_ShareOneFifoQueue()
        {
            ParameterStore parameters = new ParameterStore(Array.Empty<ParameterDefinition>());
            List<string> records = new List<string>();
            BlockingCommand blocker = new BlockingCommand(records);
            EffectCommandRegistry registry = new EffectCommandRegistry();
            registry.Register(new EffectCommandDefinition(
                name: "Block",
                displayName: "Block",
                category: "Tests",
                new[]
                {
                    new EffectCommandParameterDefinition("value", EffectCommandParameterKind.Literal)
                },
                blocker));
            registry.Register(new EffectCommandDefinition(
                name: "Record",
                displayName: "Record",
                category: "Tests",
                new[]
                {
                    new EffectCommandParameterDefinition("value", EffectCommandParameterKind.Literal)
                },
                new RecordingCommand(records)));
            TextAsset direct = CreateEvent(
                "20000000-0000-0000-0000-000000000001",
                "Direct",
                "",
                "",
                "Block(first);");
            TextAsset queued = CreateEvent(
                "20000000-0000-0000-0000-000000000002",
                "Queued",
                "second",
                "",
                "Record(second);");
            GameEventDocumentJsonCodec codec = new GameEventDocumentJsonCodec();
            GameEventCatalog catalog = new GameEventCatalog(new[] { queued }, codec);
            GameEventRunner runner = new GameEventRunner(
                catalog,
                new EffectRuntime(registry),
                parameters,
                codec);
            EventContext context = new EventContext(CancellationToken.None);
            UniTask first = runner.RunAsync(direct, context);
            UniTask second = runner.TriggerAsync("second", context);

            try
            {
                CollectionAssert.AreEqual(new[] { "first-start" }, records);
            }
            finally
            {
                blocker.Release();
                await first;
                await second;
                UnityEngine.Object.DestroyImmediate(direct);
                UnityEngine.Object.DestroyImmediate(queued);
            }

            CollectionAssert.AreEqual(
                new[] { "first-start", "first-end", "second" },
                records);
        }

        [Test]
        public async Task WaitUntilIdleAsync_CompletesAfterSharedQueueDrains()
        {
            ParameterStore parameters =
                new ParameterStore(Array.Empty<ParameterDefinition>());
            List<string> records = new List<string>();
            BlockingCommand blocker = new BlockingCommand(records);
            EffectCommandRegistry registry = new EffectCommandRegistry();
            registry.Register(new EffectCommandDefinition(
                name: "Block",
                displayName: "Block",
                category: "Tests",
                new[]
                {
                    new EffectCommandParameterDefinition(
                        "value",
                        EffectCommandParameterKind.Literal)
                },
                blocker));
            registry.Register(new EffectCommandDefinition(
                name: "Record",
                displayName: "Record",
                category: "Tests",
                new[]
                {
                    new EffectCommandParameterDefinition(
                        "value",
                        EffectCommandParameterKind.Literal)
                },
                new RecordingCommand(records)));
            TextAsset direct = CreateEvent(
                "20000000-0000-0000-0000-000000000007",
                "Direct",
                "",
                "",
                "Block(first);");
            TextAsset queued = CreateEvent(
                "20000000-0000-0000-0000-000000000008",
                "Queued",
                "second",
                "",
                "Record(second);");
            GameEventDocumentJsonCodec codec =
                new GameEventDocumentJsonCodec();
            GameEventRunner runner = new GameEventRunner(
                new GameEventCatalog(new[] { queued }, codec),
                new EffectRuntime(registry),
                parameters,
                codec);
            EventContext context =
                new EventContext(CancellationToken.None);
            UniTask first = runner.RunAsync(direct, context);
            UniTask second = runner.TriggerAsync("second", context);

            try
            {
                UniTask idle = runner.WaitUntilIdleAsync(
                    CancellationToken.None);

                Assert.That(idle.Status, Is.EqualTo(UniTaskStatus.Pending));

                blocker.Release();
                await first;
                await second;
                await idle;
            }
            finally
            {
                blocker.Release();
                UnityEngine.Object.DestroyImmediate(direct);
                UnityEngine.Object.DestroyImmediate(queued);
            }

            CollectionAssert.AreEqual(
                new[] { "first-start", "first-end", "second" },
                records);
        }

        [Test]
        public async Task QueueActivityChanged_CoversTheEntireSharedQueue()
        {
            ParameterStore parameters =
                new ParameterStore(Array.Empty<ParameterDefinition>());
            List<string> records = new List<string>();
            List<bool> activityChanges = new List<bool>();
            BlockingCommand blocker = new BlockingCommand(records);
            EffectCommandRegistry registry = new EffectCommandRegistry();
            registry.Register(new EffectCommandDefinition(
                name: "Block",
                displayName: "Block",
                category: "Tests",
                new[]
                {
                    new EffectCommandParameterDefinition(
                        "value",
                        EffectCommandParameterKind.Literal)
                },
                blocker));
            TextAsset firstFile = CreateEvent(
                "20000000-0000-0000-0000-000000000009",
                "First",
                "",
                "",
                "Block(first);");
            TextAsset secondFile = CreateEvent(
                "20000000-0000-0000-0000-000000000010",
                "Second",
                "",
                "",
                "");
            GameEventRunner runner = CreateRunner(parameters, registry);
            void RecordActivity(GameEventRunner changedRunner, bool isActive)
            {
                if (changedRunner == runner)
                {
                    activityChanges.Add(isActive);
                }
            }

            GameEventRunner.QueueActivityChanged += RecordActivity;
            UniTask first = runner.RunAsync(
                firstFile,
                new EventContext(CancellationToken.None));
            UniTask second = runner.RunAsync(
                secondFile,
                new EventContext(CancellationToken.None));

            try
            {
                CollectionAssert.AreEqual(new[] { true }, activityChanges);

                blocker.Release();
                await first;
                await second;
            }
            finally
            {
                blocker.Release();
                GameEventRunner.QueueActivityChanged -= RecordActivity;
                UnityEngine.Object.DestroyImmediate(firstFile);
                UnityEngine.Object.DestroyImmediate(secondFile);
            }

            CollectionAssert.AreEqual(new[] { true, false }, activityChanges);
        }

        [Test]
        public async Task RunAsync_InvalidDirectFileWaitsForEarlierQueuedJob()
        {
            ParameterStore parameters = new ParameterStore(Array.Empty<ParameterDefinition>());
            List<string> records = new List<string>();
            BlockingCommand blocker = new BlockingCommand(records);
            EffectCommandRegistry registry = new EffectCommandRegistry();
            registry.Register(new EffectCommandDefinition(
                name: "Block",
                displayName: "Block",
                category: "Tests",
                new[]
                {
                    new EffectCommandParameterDefinition("value", EffectCommandParameterKind.Literal)
                },
                blocker));
            GameEventRunner runner = CreateRunner(parameters, registry);
            TextAsset firstFile = CreateEvent(
                "20000000-0000-0000-0000-000000000003",
                "First",
                "",
                "",
                "Block(first);");
            TextAsset invalidFile = new TextAsset("{") { name = "Invalid.gameevent.json" };
            EventContext context = new EventContext(CancellationToken.None);
            UniTask first = runner.RunAsync(firstFile, context);
            UniTask second = default;

            try
            {
                Assert.DoesNotThrow(() => second = runner.RunAsync(invalidFile, context));
                CollectionAssert.AreEqual(new[] { "first-start" }, records);
            }
            finally
            {
                blocker.Release();
                await first;
                UnityEngine.Object.DestroyImmediate(firstFile);
                UnityEngine.Object.DestroyImmediate(invalidFile);
            }

            GameEventException exception = Assert.ThrowsAsync<GameEventException>(async () =>
                await second);
            Assert.That(exception.Code, Is.EqualTo("InvalidJson"));
        }

        [Test]
        public void Catalog_DuplicateDocumentGuidFailsFast()
        {
            const string duplicateGuid = "30000000-0000-0000-0000-000000000001";
            TextAsset first = CreateEvent(duplicateGuid, "First", "tick", "", "");
            TextAsset second = CreateEvent(duplicateGuid, "Second", "tick", "", "");

            try
            {
                GameEventException exception = Assert.Throws<GameEventException>(() =>
                    new GameEventCatalog(
                        new[] { first, second },
                        new GameEventDocumentJsonCodec()));

                Assert.That(exception.Code, Is.EqualTo("DuplicateDocumentGuid"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }
        }

        [Test]
        public void CatalogAsset_OrderIsRuntimeExecutionOrder()
        {
            ParameterStore parameters =
                new ParameterStore(Array.Empty<ParameterDefinition>());
            List<string> records = new List<string>();
            EffectCommandRegistry registry = CreateRecordingRegistry(records);
            TextAsset second = CreateEvent(
                "30000000-0000-0000-0000-000000000011",
                "Second",
                "tick",
                "",
                "Record(second);");
            TextAsset first = CreateEvent(
                "30000000-0000-0000-0000-000000000010",
                "First",
                "tick",
                "",
                "Record(first);");
            GameEventCatalogAsset asset =
                ScriptableObject.CreateInstance<GameEventCatalogAsset>();

            try
            {
                SerializedObject serialized = new SerializedObject(asset);
                SerializedProperty files = serialized.FindProperty("files");
                files.arraySize = 2;
                files.GetArrayElementAtIndex(0).objectReferenceValue = first;
                files.GetArrayElementAtIndex(1).objectReferenceValue = second;
                serialized.ApplyModifiedPropertiesWithoutUndo();

                GameEventDocumentJsonCodec codec =
                    new GameEventDocumentJsonCodec();
                GameEventRunner runner = new GameEventRunner(
                    new GameEventCatalog(asset, codec),
                    new EffectRuntime(registry),
                    parameters,
                    codec);
                runner.TriggerAsync(
                        "tick",
                        new EventContext(CancellationToken.None))
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
                UnityEngine.Object.DestroyImmediate(first);
                UnityEngine.Object.DestroyImmediate(second);
            }

            CollectionAssert.AreEqual(new[] { "first", "second" }, records);
        }

        [Test]
        public void RunAsync_ConditionFalseSkipsCommands()
        {
            ParameterStore parameters = new ParameterStore(new[]
            {
                ParameterDefinition.Int("Gate", "Gate", 0, 0, 1)
            });
            List<string> records = new List<string>();
            EffectCommandRegistry registry = CreateRecordingRegistry(records);
            TextAsset file = CreateEvent(
                "30000000-0000-0000-0000-000000000002",
                "Skipped",
                "",
                "$Gate == 1",
                "Record(should-not-run);");

            try
            {
                CreateRunner(parameters, registry).RunAsync(
                        file,
                        new EventContext(CancellationToken.None))
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(file);
            }

            Assert.That(records, Is.Empty);
        }

        [Test]
        public void RunAsyncByGuid_RunsCatalogEventAndHonorsCondition()
        {
            ParameterStore parameters = new ParameterStore(new[]
            {
                ParameterDefinition.Int("Gate", "Gate", 0, 0, 1)
            });
            List<string> records = new List<string>();
            TextAsset open = CreateEvent(
                "30000000-0000-0000-0000-000000000020",
                "Open",
                "",
                "",
                "Record(open);");
            TextAsset gated = CreateEvent(
                "30000000-0000-0000-0000-000000000021",
                "Gated",
                "",
                "$Gate == 1",
                "Record(gated);");

            try
            {
                var codec = new GameEventDocumentJsonCodec();
                var runner = new GameEventRunner(
                    new GameEventCatalog(new[] { open, gated }, codec),
                    new EffectRuntime(CreateRecordingRegistry(records)),
                    parameters,
                    codec);
                var context = new EventContext(CancellationToken.None);

                runner.RunAsync(new Guid("30000000-0000-0000-0000-000000000020"), context)
                    .GetAwaiter()
                    .GetResult();
                runner.RunAsync(new Guid("30000000-0000-0000-0000-000000000021"), context)
                    .GetAwaiter()
                    .GetResult();
                Assert.Throws<GameEventException>(() =>
                    runner.RunAsync(new Guid("30000000-0000-0000-0000-000000000099"), context));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(open);
                UnityEngine.Object.DestroyImmediate(gated);
            }

            CollectionAssert.AreEqual(new[] { "open" }, records);
        }

        [Test]
        public void ForceRunAsync_IgnoresFalseCondition()
        {
            ParameterStore parameters = new ParameterStore(new[]
            {
                ParameterDefinition.Int("Gate", "Gate", 0, 0, 1)
            });
            List<string> records = new List<string>();
            EffectCommandRegistry registry = CreateRecordingRegistry(records);
            TextAsset file = CreateEvent(
                "30000000-0000-0000-0000-000000000003",
                "Forced",
                "",
                "$Gate == 1",
                "Record(forced);");

            try
            {
                GameEventDocument document = new GameEventDocumentJsonCodec().Read(file.text);
                CreateRunner(parameters, registry).ForceRunAsync(
                        document,
                        new EventContext(CancellationToken.None))
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(file);
            }

            CollectionAssert.AreEqual(new[] { "forced" }, records);
        }

        [Test]
        public void ForceRunAsync_FailedCommandReportsItsRow()
        {
            List<string> records = new List<string>();
            TextAsset file = CreateEvent(
                "30000000-0000-0000-0000-000000000003",
                "Fails On Second Row",
                "",
                "",
                "Record(first);NotRegistered();Record(last);");

            try
            {
                GameEventDocument document = new GameEventDocumentJsonCodec().Read(file.text);
                GameEventException exception = Assert.Throws<GameEventException>(() =>
                    CreateRunner(
                            new ParameterStore(Array.Empty<ParameterDefinition>()),
                            CreateRecordingRegistry(records))
                        .ForceRunAsync(document, new EventContext(CancellationToken.None))
                        .GetAwaiter()
                        .GetResult());

                Assert.That(exception.CommandIndex, Is.EqualTo(1));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(file);
            }

            CollectionAssert.AreEqual(new[] { "first" }, records);
        }

        [Test]
        public void RunAsync_ConditionFalseDoesNotReportQueueActivity()
        {
            ParameterStore parameters = new ParameterStore(new[]
            {
                ParameterDefinition.Int("Gate", "Gate", 0, 0, 1)
            });
            TextAsset file = CreateEvent(
                "30000000-0000-0000-0000-000000000012",
                "Skipped Without Input Lock",
                "",
                "$Gate == 1",
                "");
            GameEventRunner runner = CreateRunner(
                parameters,
                new EffectCommandRegistry());
            var activityChanges = new List<bool>();
            void RecordActivity(GameEventRunner changedRunner, bool isActive)
            {
                if (changedRunner == runner)
                {
                    activityChanges.Add(isActive);
                }
            }

            GameEventRunner.QueueActivityChanged += RecordActivity;
            try
            {
                runner.RunAsync(file, new EventContext(CancellationToken.None))
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                GameEventRunner.QueueActivityChanged -= RecordActivity;
                UnityEngine.Object.DestroyImmediate(file);
            }

            Assert.That(activityChanges, Is.Empty);
        }

        [Test]
        public void TriggerEventCommand_ExecutesCatalogEventInTheCurrentJob()
        {
            ParameterStore parameters =
                new ParameterStore(Array.Empty<ParameterDefinition>());
            var records = new List<string>();
            TextAsset nested = CreateEvent(
                "30000000-0000-0000-0000-000000000013",
                "Nested",
                "",
                "",
                "Record(nested);");
            TextAsset outer = CreateEvent(
                "30000000-0000-0000-0000-000000000014",
                "Outer",
                "",
                "",
                "Record(before);" +
                "TriggerEvent(30000000-0000-0000-0000-000000000013);" +
                "Record(after);");

            try
            {
                var codec = new GameEventDocumentJsonCodec();
                var catalog = new GameEventCatalog(new[] { nested }, codec);
                var registry = CreateRecordingRegistry(records);
                var router = new GameEventCommandRouter();
                foreach (var definition in
                         GameEventEffectCommandModule.CreateDefinitions(router))
                {
                    registry.Register(definition);
                }
                var runner = new GameEventRunner(
                    catalog,
                    new EffectRuntime(registry),
                    parameters,
                    codec);
                router.Initialize(runner);

                runner.RunAsync(outer, new EventContext(CancellationToken.None))
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(outer);
                UnityEngine.Object.DestroyImmediate(nested);
            }

            CollectionAssert.AreEqual(
                new[] { "before", "nested", "after" },
                records);
        }

        [Test]
        public void RuntimeBootstrapper_WiresTriggerEventCommandToItsRunner()
        {
            TextAsset nested = CreateEvent(
                "30000000-0000-0000-0000-000000000015",
                "Nested Bootstrap Event",
                "",
                "",
                "");
            TextAsset outer = CreateEvent(
                "30000000-0000-0000-0000-000000000016",
                "Outer Bootstrap Event",
                "",
                "",
                "TriggerEvent(30000000-0000-0000-0000-000000000015);");
            TextAsset parameterTable = new TextAsset(
                "{\"SchemaVersion\":1," +
                "\"TableGuid\":\"30000000-0000-0000-0000-000000000017\"," +
                "\"DisplayName\":\"Bootstrap Parameters\"," +
                "\"Parameters\":[{\"Key\":\"Unused\"," +
                "\"DisplayName\":\"Unused\",\"Type\":\"Bool\"," +
                "\"InitialValue\":\"false\"}]}\n");
            GameEventCatalogAsset asset =
                ScriptableObject.CreateInstance<GameEventCatalogAsset>();
            GameEventRuntime runtime = null;

            try
            {
                SerializedObject serialized = new SerializedObject(asset);
                SerializedProperty files = serialized.FindProperty("files");
                files.arraySize = 2;
                files.GetArrayElementAtIndex(0).objectReferenceValue = nested;
                files.GetArrayElementAtIndex(1).objectReferenceValue = outer;
                serialized.ApplyModifiedPropertiesWithoutUndo();
                asset.SetParameterTables(new[] { parameterTable });
                Type factoryType = typeof(GameEventEffectCommandModuleFactory);
                asset.SetCommandModules(new[]
                {
                    new EffectCommandModuleReference(
                        factoryType.Assembly.GetName().Name,
                        $"{factoryType.FullName}, {factoryType.Assembly.GetName().Name}")
                });
                asset.SetEnabledCommandNames(new[] { "TriggerEvent" });

                runtime = GameEventRuntimeBootstrapper.Create(asset);
                runtime.Events.RunAsync(outer, new EventContext(CancellationToken.None))
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(asset);
                UnityEngine.Object.DestroyImmediate(parameterTable);
                UnityEngine.Object.DestroyImmediate(outer);
                UnityEngine.Object.DestroyImmediate(nested);
            }
        }

        [Test]
        public void RunAsync_InvalidConditionFailsExplicitly()
        {
            ParameterStore parameters = new ParameterStore(Array.Empty<ParameterDefinition>());
            TextAsset file = CreateEvent(
                "30000000-0000-0000-0000-000000000003",
                "Invalid Condition",
                "",
                "$Missing == 1",
                "");

            try
            {
                GameEventException exception = Assert.Throws<GameEventException>(() =>
                    CreateRunner(parameters, new EffectCommandRegistry()).RunAsync(
                            file,
                            new EventContext(CancellationToken.None))
                        .GetAwaiter()
                        .GetResult());

                Assert.That(exception.Code, Is.EqualTo("ConditionFailed"));
                Assert.That(exception.EventFile, Is.SameAs(file));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(file);
            }
        }

        [Test]
        public void RunAsync_EffectFailureFailsExplicitly()
        {
            ParameterStore parameters = new ParameterStore(Array.Empty<ParameterDefinition>());
            TextAsset file = CreateEvent(
                "30000000-0000-0000-0000-000000000004",
                "Unknown Effect",
                "",
                "",
                "Missing();");

            try
            {
                GameEventException exception = Assert.Throws<GameEventException>(() =>
                    CreateRunner(parameters, new EffectCommandRegistry()).RunAsync(
                            file,
                            new EventContext(CancellationToken.None))
                        .GetAwaiter()
                        .GetResult());

                Assert.That(exception.Code, Is.EqualTo("EffectFailed"));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(file);
            }
        }

        [Test]
        public async Task RunAsync_CancellationDuringCommandPropagatesCancellation()
        {
            ParameterStore parameters = new ParameterStore(Array.Empty<ParameterDefinition>());
            List<string> records = new List<string>();
            BlockingCommand blocker = new BlockingCommand(records);
            EffectCommandRegistry registry = new EffectCommandRegistry();
            registry.Register(new EffectCommandDefinition(
                name: "Block",
                displayName: "Block",
                category: "Tests",
                new[]
                {
                    new EffectCommandParameterDefinition("value", EffectCommandParameterKind.Literal)
                },
                blocker));
            TextAsset file = CreateEvent(
                "30000000-0000-0000-0000-000000000006",
                "Cancellation During Command",
                "",
                "",
                "Block(running);");
            CancellationTokenSource cancellation = new CancellationTokenSource();

            try
            {
                UniTask operation = CreateRunner(parameters, registry).RunAsync(
                    file,
                    new EventContext(cancellation.Token));
                CollectionAssert.AreEqual(new[] { "running-start" }, records);

                cancellation.Cancel();

                Assert.CatchAsync<OperationCanceledException>(async () => await operation);
            }
            finally
            {
                cancellation.Dispose();
                UnityEngine.Object.DestroyImmediate(file);
            }

            CollectionAssert.AreEqual(new[] { "running-start" }, records);
        }

        [Test]
        public void RunAsync_CancelledContextCancelsWithoutExecuting()
        {
            ParameterStore parameters = new ParameterStore(Array.Empty<ParameterDefinition>());
            List<string> records = new List<string>();
            TextAsset file = CreateEvent(
                "30000000-0000-0000-0000-000000000005",
                "Cancelled",
                "",
                "",
                "Record(should-not-run);");
            CancellationTokenSource cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            try
            {
                Assert.Throws<OperationCanceledException>(() =>
                    CreateRunner(parameters, CreateRecordingRegistry(records)).RunAsync(
                            file,
                            new EventContext(cancellation.Token))
                        .GetAwaiter()
                        .GetResult());
            }
            finally
            {
                cancellation.Dispose();
                UnityEngine.Object.DestroyImmediate(file);
            }

            Assert.That(records, Is.Empty);
        }

        private static EffectCommandRegistry CreateRecordingRegistry(List<string> records)
        {
            EffectCommandRegistry registry = new EffectCommandRegistry();
            registry.Register(new EffectCommandDefinition(
                name: "Record",
                displayName: "Record",
                category: "Tests",
                new[]
                {
                    new EffectCommandParameterDefinition("value", EffectCommandParameterKind.Literal)
                },
                new RecordingCommand(records)));
            return registry;
        }

        private static GameEventRunner CreateRunner(
            ParameterStore parameters,
            EffectCommandRegistry registry)
        {
            GameEventDocumentJsonCodec codec = new GameEventDocumentJsonCodec();
            return new GameEventRunner(
                new GameEventCatalog(Array.Empty<TextAsset>(), codec),
                new EffectRuntime(registry),
                parameters,
                codec);
        }

        private static void RegisterSetParameter(
            EffectCommandRegistry registry,
            ParameterStore parameters,
            GameFlowExpressions expressions)
        {
            registry.Register(new EffectCommandDefinition(
                name: "SetParameter",
                displayName: "Set Parameter",
                category: "Parameters",
                new[]
                {
                    new EffectCommandParameterDefinition("key", EffectCommandParameterKind.ParameterKey),
                    new EffectCommandParameterDefinition("value", EffectCommandParameterKind.Literal)
                },
                new SetParameterCommand(parameters)));
        }

        private static TextAsset CreateEvent(
            string documentGuid,
            string displayName,
            string triggerTiming,
            string condition,
            string commands)
        {
            string json = "{"
                + "\"SchemaVersion\":2,"
                + "\"DocumentGuid\":\"" + documentGuid + "\","
                + "\"DisplayName\":\"" + displayName + "\","
                + "\"TriggerTiming\":\"" + triggerTiming + "\","
                + "\"Condition\":\"" + condition + "\","
                + "\"Commands\":\"" + commands + "\""
                + "}";
            return new TextAsset(json) { name = displayName + ".gameevent.json" };
        }
    }
}
