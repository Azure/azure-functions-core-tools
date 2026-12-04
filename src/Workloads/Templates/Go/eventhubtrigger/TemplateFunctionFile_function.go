package main

import (
	"context"
	"log/slog"

	"github.com/azure/azure-functions-golang-worker/sdk"
	"github.com/azure/azure-functions-golang-worker/sdk/bindings"
)

func init() {
	app.EventHub("TemplateFunctionName", handleTemplateFunctionName,
		sdk.WithEventHubName("EventHubNameValue"),
		sdk.WithConnection("ConnectionValue"),
		sdk.WithConsumerGroup("ConsumerGroupValue"),
	)
}

func handleTemplateFunctionName(ctx context.Context, message bindings.EventHubMessage) error {
	slog.InfoContext(ctx, "Event Hubs function executed", "sequence_number", message.SequenceNumber)
	return nil
}
