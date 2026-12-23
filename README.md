<h1 align="center">
  <a href="https://github.com/orangebeard-io/dotnet-client">
    <img src="https://raw.githubusercontent.com/orangebeard-io/dotnet-client/master/.github/logo.svg" alt="Orangebeard.io .Net Client" height="200">
  </a>
  <br>Orangebeard.io .Net Client<br>
</h1>

<h4 align="center">Orangebeard .Net client for .Net based Orangebeard Listeners.</h4>

<p align="center">
  <a href="https://github.com/orangebeard-io/java-client/actions">
    <img src="https://img.shields.io/github/workflow/status/orangebeard-io/java-client/release?style=flat-square"
      alt="Build Status" />
  </a>
  <a href="https://github.com/orangebeard-io/java-client/blob/master/LICENSE">
    <img src="https://img.shields.io/github/license/orangebeard-io/dotnet-client?style=flat-square"
      alt="License" />
  </a>
</p>

<div align="center">
  <h4>
    <a href="https://orangebeard.io">Orangebeard</a> |
    <a href="#installation">Installation</a>
  </h4>
</div>

## Installation

### Build/Download the dll

### Set configuration parameters:

- *orangebeard.endpoint* - You Orangebeard API Url
- *orangebeard.project* - The project to report to
- *orangebeard.testset* - The testset name to report
- *orangebeard.description* - [Optional] The description for the test run
- *orangebeard.attributes* - [Optional] Attributes to set to the test run
- *orangebeard.accessToken* - A personal access token with the `Listener` scope (`obp_...`). The listener token (UUID) is deprecated and stops working on 1 April 2027
- *orangebeard.fileupload.patterns* - [Optional] A semicolon-separated list of regular expressions to match when
  deciding to upload file references from log entries as attachments
- *orangebeard.finishtestruntimeout* - [Optional, default: 300] The max number of seconds to wait for all Orangebeard
  calls to be processed. 

### Checking a run before reporting to it

`GetTestRunState(testRunUuid)` tells whether a run that was started elsewhere is still open: `Running`, `Finished`,
`Processed` (finished in the last 24 hours and stored) or `Unknown`. It returns `null` when there is no usable answer, for
example from an older Orangebeard installation. It waits at most 10 seconds and never throws.

### Finish result and run info file

`FinishTestRun` logs `Orangebeard: test run <id> recorded: <url>` once Orangebeard has accepted the finish. To get the
result in code, call `FinishTestRunWithResult`, which returns a `FinishTestRunResult` (`Status`, `TestRunId`, `Url`).
Statuses: `Accepted`, `Queued`, `AlreadyFinished`, `NotFound`, plus the client-side `NotStarted` (the run could not be
started) and `Unknown` (an unusable response). Parsing never throws.

When the environment variable `ORANGEBEARD_RUN_INFO_FILE` is set, one JSON line is appended per run:

```json
{"testRunUUID":"...","testRunId":1234,"status":"ACCEPTED","url":"https://example.orangebeard.app/acme/p/my%20project/test-results/1234","project":"my project","endpoint":"https://example.orangebeard.app/acme"}
```

A run that could not be started is written as `NOT_STARTED` with `testRunUUID` null and a `reason`. Nothing is written
when the variable is not set, or when the finish call itself fails.
