const { app } = require('@azure/functions');

app.storageBlob('BlobFunction', {
    path: 'PathValue/{name}',
    connection: 'ConnectionValue',
    handler: (blob, context) => {
        context.log(`Processed blob (${blob.length} bytes).`);
    }
});
