package main

import (
	"context"
	"log/slog"

	"github.com/azure/azure-functions-golang-worker/sdk"
	"github.com/azure/azure-functions-golang-worker/sdk/bindings"
)

func init() {
	app.ServiceBusTopic("TemplateFunctionName", handleTemplateFunctionName,
		sdk.WithTopicName("TopicNameValue"),
		sdk.WithSubscriptionName("SubscriptionNameValue"),
		sdk.WithConnection("ConnectionValue"),
	)
}

func handleTemplateFunctionName(ctx context.Context, message bindings.ServiceBusMessage) error {
	slog.InfoContext(ctx, "Service Bus topic function executed", "message_id", message.MessageId)
	return nil
}
