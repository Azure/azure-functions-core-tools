package main

import (
	"context"
	"log/slog"

	"github.com/azure/azure-functions-golang-worker/sdk"
	"github.com/azure/azure-functions-golang-worker/sdk/bindings"
)

func init() {
	app.ServiceBusQueue("TemplateFunctionName", handleTemplateFunctionName,
		sdk.WithQueueName("QueueNameValue"),
		sdk.WithConnection("ConnectionValue"),
	)
}

func handleTemplateFunctionName(ctx context.Context, message bindings.ServiceBusMessage) error {
	slog.InfoContext(ctx, "Service Bus queue function executed", "message_id", message.MessageId)
	return nil
}
