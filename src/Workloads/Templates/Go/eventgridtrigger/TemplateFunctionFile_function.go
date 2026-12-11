package main

import (
	"context"
	"log/slog"

	"github.com/azure/azure-functions-golang-worker/sdk/bindings"
)

func init() {
	app.EventGrid("TemplateFunctionName", handleTemplateFunctionName)
}

func handleTemplateFunctionName(ctx context.Context, event bindings.EventGridEvent) error {
	slog.InfoContext(ctx, "Event Grid function executed", "event_type", event.EventType, "subject", event.Subject)
	return nil
}
