# Azure Functions CLI Java workload

This workload extends the Azure Functions CLI (`azfunc`) with Maven-based Java
project and function templates.

## Install

```shell
azfunc workload install java
```

## Requirements

Use Azure Functions CLI v5. Install JDK 21 and set `JAVA_HOME`. Install Apache
Maven 3.6 or later and make `mvn` available on `PATH`, or use the project's
`mvnw` wrapper.

## Usage

### Getting started

List the available templates, create a project, and add a function:

```shell
azfunc new list
azfunc new app --language java --output MyApp
cd MyApp
azfunc new httptrigger --name Hello
```

Add `-?` to any `azfunc new` command to see its options, for example
`azfunc new app --language java -?`.

### Run

From the project directory, build the app with Maven and run it:

```shell
azfunc run
```

Run `azfunc run -?` for more options.

## Learn more

- [Azure Functions Java developer guide](https://learn.microsoft.com/azure/azure-functions/functions-reference-java)
