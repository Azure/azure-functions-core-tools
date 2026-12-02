const { app } = require('@azure/functions');

app.serviceBusTopic('ServiceBusTopicFunction', {
    connection: 'ConnectionValue',
    topicName: 'TopicNameValue',
    subscriptionName: 'SubscriptionNameValue',
    handler: (message, context) => {
        context.log('Processed Service Bus topic message:', message);
    }
});
