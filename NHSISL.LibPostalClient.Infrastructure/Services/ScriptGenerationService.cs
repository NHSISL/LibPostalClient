// ---------------------------------------------------------------
// Copyright (c) North East London ICB. All rights reserved.
// ---------------------------------------------------------------

using ADotNet.Clients;
using ADotNet.Models.Pipelines.GithubPipelines.DotNets;
using ADotNet.Models.Pipelines.GithubPipelines.DotNets.Tasks;
using ADotNet.Models.Pipelines.GithubPipelines.DotNets.Tasks.SetupDotNetTaskV5s;

namespace NHSISL.LibPostalClient.Infrastructure.Services
{
    internal class ScriptGenerationService
    {
        private readonly ADotNetClient adotNetClient;

        public ScriptGenerationService() =>
            this.adotNetClient = new ADotNetClient();

        public void GenerateBuildScript()
        {
            string branchName = "main";

            var githubPipeline = new GithubPipeline
            {
                Name = "Build",

                OnEvents = new Events
                {
                    Push = new PushEvent
                    {
                        Branches = new string[] { branchName }
                    },

                    PullRequest = new PullRequestEvent
                    {
                        Types = new string[] { "opened", "synchronize", "reopened", "closed" }
                    }
                },

                EnvironmentVariables = new Dictionary<string, string>
                {
                    { "IS_RELEASE_CANDIDATE", EnvironmentVariables.IsGitHubReleaseCandidate() }
                },

                Jobs = new Dictionary<string, Job>
                {
                    {
                        "Build",
                        new Job
                        {
                            RunsOn = BuildMachines.UbuntuLatest,

                            Steps = new List<GithubTask>
                            {
                                new CheckoutTaskV5
                                {
                                    Name = "Check Out"
                                },

                                new SetupDotNetTaskV5
                                {
                                    Name = "Setup Dot Net Version",

                                    With = new TargetDotNetVersionV5
                                    {
                                        DotNetVersion = "10.x"
                                    }
                                },

                                new RestoreTask
                                {
                                    Name = "Restore"
                                },

                                new DotNetBuildTask
                                {
                                    Name = "Build"
                                },

                                new TestTask
                                {
                                    Name = "Test",

                                    Run = "dotnet test --solution LibPostalClient.slnx " +
                                        "--no-build --verbosity normal --ignore-exit-code 8"
                                }
                            }
                        }
                    },
                    {
                        "add_tag",
                        new TagJobV3(
                            runsOn: BuildMachines.UbuntuLatest,
                            dependsOn: "build",
                            projectRelativePath: "NHSISL.LibPostalClient/NHSISL.LibPostalClient.csproj",
                            branchName: branchName)
                    },
                    {
                        "publish",
                        new NugetTrustedPublishingJob(
                            runsOn: BuildMachines.UbuntuLatest,
                            dependsOn: "add_tag",
                            nugetUser: "${{ secrets.NUGET_USER }}",
                            dotNetVersion: "10.0.100")
                    }
                }
            };

            string buildScriptPath = "../../../../.github/workflows/build.yml";
            string directoryPath = Path.GetDirectoryName(buildScriptPath);

            if (!Directory.Exists(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }

            this.adotNetClient.SerializeAndWriteToFile(
                githubPipeline,
                path: buildScriptPath);
        }

        public void GeneratePrLinterScript()
        {
            var githubPipeline = new GithubPipeline
            {
                Name = "PR Linter",

                OnEvents = new Events
                {
                    PullRequest = new PullRequestEvent
                    {
                        Types = new string[]
                        {
                            "opened",
                            "synchronize",
                            "reopened",
                            "edited",
                            "closed",
                            "labeled",
                            "unlabeled"
                        }
                    }
                },

                Jobs = new Dictionary<string, Job>
                {
                    {
                        "label",
                        new LabelJobV3(runsOn: BuildMachines.UbuntuLatest)
                        {
                            Name = "Label"
                        }
                    },
                    {
                        "checkReleaseRequirements",
                        CreateCheckReleaseRequirementsJob(dependsOn: "label")
                    },
                    {
                        "require_issue_or_task",
                        new RequireIssueOrTaskJobV2()
                    },
                    {
                        "set_author_as_pr_assignee",
                        new SetAuthorAsPrAssigneeJobV2(BuildMachines.UbuntuLatest)
                    }
                }
            };

            string prLinterScriptPath = "../../../../.github/workflows/prLinter.yml";
            string directoryPath = Path.GetDirectoryName(prLinterScriptPath);

            if (!Directory.Exists(directoryPath))
            {
                Directory.CreateDirectory(directoryPath);
            }

            this.adotNetClient.SerializeAndWriteToFile(
                githubPipeline,
                path: prLinterScriptPath);
        }

        private static Job CreateCheckReleaseRequirementsJob(string dependsOn)
        {
            return new Job
            {
                Name = "Check Release Requirements",
                RunsOn = BuildMachines.UbuntuLatest,
                Needs = [dependsOn],

                If =
                    "${{ !cancelled() && "
                        + "startsWith(github.event.pull_request.title, 'RELEASES:') }}",

                Steps = new List<GithubTask>
                {
                    new GithubTask
                    {
                        Name = "Check Release Title And Labels",
                        Uses = "actions/github-script@v8",

                        With = new Dictionary<string, string>
                        {
                            { "github-token", "${{ secrets.GITHUB_TOKEN }}" },
                            {
                                "script",
                                """
                                const pullRequest = context.payload.pull_request;

                                if (!pullRequest) {
                                  console.log('No pull request context available.');
                                  return;
                                }

                                const releasePrefix = 'RELEASES:';
                                const title = pullRequest.title;

                                if (!title.startsWith(releasePrefix)) {
                                  console.log(`PR title does not start with '${releasePrefix}'. Skipping release checks.`);
                                  return;
                                }

                                const errors = [];
                                const releaseTitlePattern = /^RELEASES:\s{1,2}v\d+\.\d+\.\d+(\.\d+)?$/;

                                if (!releaseTitlePattern.test(title)) {
                                  errors.push(
                                    `PR title '${title}' is invalid. '${releasePrefix}' must be followed by 1 or 2 ` +
                                    `whitespaces and then only a version in the format vX.Y.Z or vX.Y.Z.W ` +
                                    `(e.g. 'RELEASES: v1.2.3' or 'RELEASES: v1.2.4.5'). No other text is allowed.`);
                                }

                                const labels = await github.paginate(github.rest.issues.listLabelsOnIssue, {
                                  owner: context.repo.owner,
                                  repo: context.repo.repo,
                                  issue_number: pullRequest.number,
                                  per_page: 100
                                });

                                const labelNames = labels.map(label => label.name);
                                console.log(`PR labels: ${labelNames.join(', ') || '(none)'}`);

                                if (!labelNames.includes('RELEASES')) {
                                  errors.push(`A '${releasePrefix}' PR must be labelled with 'RELEASES'.`);
                                }

                                if (!labelNames.includes('PROVISION') && !labelNames.includes('CODE')) {
                                  errors.push(
                                    `A '${releasePrefix}' PR must be labelled with at least one of ` +
                                    `'PROVISION' or 'CODE' (both may be applied).`);
                                }

                                if (errors.length > 0) {
                                  errors.forEach(error => core.error(error));
                                  core.setFailed('PR does not meet the release requirements.');
                                  return;
                                }

                                console.log('PR meets the release requirements.');
                                """
                            }
                        }
                    }
                },

                Permissions = new Dictionary<string, string>
                {
                    { "contents", "read" },
                    { "issues", "read" },
                    { "pull-requests", "read" }
                }
            };
        }
    }
}
