const { app } = require('@azure/functions');

app.serviceBusQueue('ServiceBusQueueFunction', {
    connection: 'ConnectionValue',
    queueName: 'QueueNameValue',
    handler: (message, context) => {
        context.log('Processed Service Bus queue message:', message);
    }
});
