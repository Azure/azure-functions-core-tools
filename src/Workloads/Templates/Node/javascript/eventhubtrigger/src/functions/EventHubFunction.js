const { app } = require('@azure/functions');

app.eventHub('EventHubFunction', {
    connection: 'ConnectionValue',
    eventHubName: 'EventHubNameValue',
    consumerGroup: 'ConsumerGroupValue',
    cardinality: 'many',
    handler: (messages, context) => {
        for (const message of messages) {
            context.log('Processed Event Hubs message:', message);
        }
    }
});
