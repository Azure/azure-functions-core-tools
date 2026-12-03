const { app } = require('@azure/functions');

app.storageBlob('EventGridBlobFunction', {
    path: 'PathValue/{name}',
    connection: 'ConnectionValue',
    source: 'EventGrid',
    handler: (blob, context) => {
        context.log(`Processed blob (${blob.length} bytes).`);
    }
});
