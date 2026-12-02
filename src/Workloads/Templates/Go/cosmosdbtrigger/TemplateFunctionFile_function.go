package main

import (
	"context"
	"log/slog"

	"github.com/azure/azure-functions-golang-worker/sdk"
	"github.com/azure/azure-functions-golang-worker/sdk/bindings"
)

func init() {
	app.CosmosDB("TemplateFunctionName", handleTemplateFunctionName,
		sdk.WithDatabase("DatabaseNameValue"),
		sdk.WithContainer("ContainerNameValue"),
		sdk.WithConnection("ConnectionValue"),
		sdk.WithLeaseContainer("leases"),
		sdk.WithCreateLeaseContainerIfNotExists(true),
	)
}

func handleTemplateFunctionName(ctx context.Context, documents []bindings.CosmosDocument) error {
	slog.InfoContext(ctx, "Cosmos DB function executed", "document_count", len(documents))
	return nil
}
