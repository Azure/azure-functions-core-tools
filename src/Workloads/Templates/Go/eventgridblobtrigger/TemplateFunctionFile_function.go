package main

import (
	"context"
	"log/slog"

	"github.com/azure/azure-functions-golang-worker/sdk"
)

func init() {
	app.Blob("TemplateFunctionName", handleTemplateFunctionName,
		sdk.WithPath("PathValue/{name}"),
		sdk.WithConnection("ConnectionValue"),
		sdk.WithSource("EventGrid"),
	)
}

func handleTemplateFunctionName(ctx context.Context, data []byte) error {
	slog.InfoContext(ctx, "Event Grid blob function executed", "size", len(data))
	return nil
}
