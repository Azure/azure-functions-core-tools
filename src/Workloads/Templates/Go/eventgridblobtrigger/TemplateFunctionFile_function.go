package main

import (
	"context"
	"fmt"
	"io"
	"log/slog"

	"github.com/Azure/azure-sdk-for-go/sdk/storage/azblob/blob"
	"github.com/azure/azure-functions-golang-worker/sdk"
	_ "github.com/azure/azure-functions-golang-worker/triggers/blob" // registers the *blob.Client factory for app.Blob
)

func init() {
	app.Blob("TemplateFunctionName", handleTemplateFunctionName,
		sdk.WithPath("PathValue/{name}"),
		sdk.WithConnection("ConnectionValue"),
		sdk.WithSource("EventGrid"),
	)
}

func handleTemplateFunctionName(ctx context.Context, client *blob.Client) error {
	get, err := client.DownloadStream(ctx, nil)
	if err != nil {
		return fmt.Errorf("error downloading blob: %w", err)
	}
	defer get.Body.Close()

	data, err := io.ReadAll(get.Body)
	if err != nil {
		return fmt.Errorf("error reading blob body: %w", err)
	}

	slog.InfoContext(ctx, "Event Grid blob function executed", "url", client.URL(), "size", len(data))
	return nil
}
