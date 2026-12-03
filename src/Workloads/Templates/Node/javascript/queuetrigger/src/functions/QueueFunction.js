const { app } = require('@azure/functions');

app.storageQueue('QueueFunction', {
    queueName: 'QueueNameValue',
    connection: 'ConnectionValue',
    handler: (queueItem, context) => {
        context.log('Processed queue item:', queueItem);
    }
});
