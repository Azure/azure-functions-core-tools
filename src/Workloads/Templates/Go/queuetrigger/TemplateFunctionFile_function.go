package main

import (
	"context"
	"log/slog"

	"github.com/azure/azure-functions-golang-worker/sdk"
	"github.com/azure/azure-functions-golang-worker/sdk/bindings"
)

func init() {
	app.Queue("TemplateFunctionName", handleTemplateFunctionName,
		sdk.WithQueueName("QueueNameValue"),
		sdk.WithConnection("ConnectionValue"),
	)
}

func handleTemplateFunctionName(ctx context.Context, message bindings.QueueMessage) error {
	slog.InfoContext(ctx, "Queue function executed", "message_id", message.Id)
	return nil
}
