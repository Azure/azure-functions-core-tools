# Java workload (developer notes)

Repository-only test guidance.

Run the workload template tests from the repository root:

```shell
dotnet test test/Workloads/Templates/Java.Tests
```

To package a generated project with each trigger template, run the explicit
integration test. It requires JDK 21 or later, Maven 3.6 or later, and access to
Maven Central:

```shell
dotnet test test/Workloads/Templates/Java.Tests -- --explicit only --filter-trait Category=Java
```
